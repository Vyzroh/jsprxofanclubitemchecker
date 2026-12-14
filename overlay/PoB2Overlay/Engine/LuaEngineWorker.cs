using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using PoB2Overlay.Models;

namespace PoB2Overlay.Engine;

public interface ILuaEngineWorker : IAsyncDisposable
{
    Task<PingResponse> PingAsync(CancellationToken ct = default);
    Task<LoadBuildResponse> LoadBuildXmlAsync(string xml, string buildName, int? savedLoadoutIndex = null, CancellationToken ct = default);
    Task<ImportCharacterResponse> ImportCharacterJsonAsync(string characterJson, string buildName, CancellationToken ct = default);
    Task<EvaluateItemResponse> EvaluateItemAsync(string rawItemText, string qualityMode = "actual", CancellationToken ct = default, string equippedQualityMode = "actual");
    Task<SetContextResponse> SetContextAsync(SetContextRequest request, CancellationToken ct = default);
    Task<EquipItemResponse> EquipItemAsync(string rawItemText, string slotName, CancellationToken ct = default);
}

public sealed class LuaEngineWorker : ILuaEngineWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private sealed record LuaWorkItem(string RequestJson, TaskCompletionSource<string> Completion);

    private readonly Pob2Paths _paths;
    private readonly Channel<LuaWorkItem> _channel;
    private readonly Thread _workerThread;
    private readonly TaskCompletionSource _readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    public LuaEngineWorker(Pob2Paths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _channel = Channel.CreateUnbounded<LuaWorkItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        _workerThread = new Thread(WorkerLoop)
        {
            Name = "PoB2-LuaJIT-Worker",
            IsBackground = true
        };
        _workerThread.Start();
    }

    public Task<PingResponse> PingAsync(CancellationToken ct = default)
        => DispatchAsync<PingResponse>(new { action = "ping" }, ct);

    public Task<LoadBuildResponse> LoadBuildXmlAsync(string xml, string buildName, int? savedLoadoutIndex = null, CancellationToken ct = default)
        => DispatchAsync<LoadBuildResponse>(new { action = "load_build_xml", xml, buildName, savedLoadoutIndex }, ct);

    public Task<ImportCharacterResponse> ImportCharacterJsonAsync(string characterJson, string buildName, CancellationToken ct = default)
        => DispatchAsync<ImportCharacterResponse>(new { action = "import_character_json", characterJson, buildName }, ct);

    public Task<EvaluateItemResponse> EvaluateItemAsync(string rawItemText, string qualityMode = "actual", CancellationToken ct = default, string equippedQualityMode = "actual")
        => DispatchAsync<EvaluateItemResponse>(new { action = "evaluate_item", rawItemText, qualityMode, equippedQualityMode }, ct);

    public Task<SetContextResponse> SetContextAsync(SetContextRequest request, CancellationToken ct = default)
        => DispatchAsync<SetContextResponse>(new
        {
            action = "set_context",
            loadoutIndex = request.LoadoutIndex,
            weaponSet = request.WeaponSet,
            useSecondWeaponSet = request.UseSecondWeaponSet,
            mainSocketGroup = request.MainSocketGroup,
            qualityMode = request.QualityMode,
            equippedQualityMode = request.EquippedQualityMode
        }, ct);

    public Task<EquipItemResponse> EquipItemAsync(string rawItemText, string slotName, CancellationToken ct = default)
        => DispatchAsync<EquipItemResponse>(new { action = "equip_item", rawItemText, slotName }, ct);

    private async Task<T> DispatchAsync<T>(object requestPayload, CancellationToken ct)
    {
        await _readyTcs.Task.WaitAsync(ct).ConfigureAwait(false);
        string json = JsonSerializer.Serialize(requestPayload);
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
        await _channel.Writer.WriteAsync(new LuaWorkItem(json, tcs), ct).ConfigureAwait(false);
        string responseJson = await tcs.Task.ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(responseJson, JsonOptions)
            ?? throw new InvalidOperationException($"Lua bridge returned null for {typeof(T).Name}.");
    }

    private void WorkerLoop()
    {
        IntPtr L = IntPtr.Zero;
        try
        {
            if (!LuaNative.SetDllDirectoryW(_paths.RuntimeDir))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"SetDllDirectoryW failed for '{_paths.RuntimeDir}'");
            }

            if (LuaNative.LoadLibraryW(_paths.LuaDllPath) == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to load '{_paths.LuaDllPath}'");
            }

            Directory.SetCurrentDirectory(_paths.SrcDir);

            L = LuaNative.luaL_newstate();
            if (L == IntPtr.Zero)
            {
                throw new InvalidOperationException("luaL_newstate returned NULL.");
            }
            LuaNative.luaL_openlibs(L);

            byte[] scriptBytes = File.ReadAllBytes(_paths.BridgeScriptPath);
            int loadRc = LuaNative.luaL_loadbuffer(L, scriptBytes, (UIntPtr)scriptBytes.Length, "OverlayBridge.lua");
            if (loadRc != 0)
            {
                throw new InvalidOperationException($"luaL_loadbuffer failed: {LuaNative.PopLuaString(L)}");
            }

            int callRc = LuaNative.lua_pcall(L, 0, 0, 0);
            if (callRc != 0)
            {
                throw new InvalidOperationException($"OverlayBridge.lua bootstrap failed: {LuaNative.PopLuaString(L)}");
            }

            LuaNative.lua_settop(L, 0);
            _readyTcs.TrySetResult();

            var reader = _channel.Reader;
            while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
            {
                while (reader.TryRead(out var item))
                {
                    if (item.Completion.Task.IsCanceled)
                    {
                        continue;
                    }

                    try
                    {
                        if (!string.Equals(Directory.GetCurrentDirectory(), _paths.SrcDir, StringComparison.OrdinalIgnoreCase))
                        {
                            Directory.SetCurrentDirectory(_paths.SrcDir);
                        }

                        LuaNative.lua_getfield(L, LuaNative.LUA_GLOBALSINDEX, "OverlayBridge_Dispatch");
                        byte[] reqBytes = Encoding.UTF8.GetBytes(item.RequestJson);
                        LuaNative.lua_pushlstring(L, reqBytes, (UIntPtr)reqBytes.Length);
                        int rc = LuaNative.lua_pcall(L, 1, 1, 0);
                        string result = LuaNative.PopLuaString(L);
                        if (rc != 0)
                        {
                            item.Completion.TrySetException(new InvalidOperationException($"OverlayBridge_Dispatch Lua error: {result}"));
                        }
                        else
                        {
                            item.Completion.TrySetResult(result);
                        }
                    }
                    catch (Exception ex)
                    {
                        LuaNative.lua_settop(L, 0);
                        item.Completion.TrySetException(ex);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _readyTcs.TrySetException(ex);
        }
        finally
        {
            if (L != IntPtr.Zero)
            {
                LuaNative.lua_close(L);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }
        _disposed = true;
        _channel.Writer.TryComplete();
        if (_workerThread.IsAlive)
        {
            _workerThread.Join(TimeSpan.FromSeconds(3));
        }
        return ValueTask.CompletedTask;
    }
}
