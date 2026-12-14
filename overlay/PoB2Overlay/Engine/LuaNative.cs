using System.Runtime.InteropServices;
using System.Text;

namespace PoB2Overlay.Engine;

internal static class LuaNative
{
    public const int LUA_GLOBALSINDEX = -10002;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetDllDirectoryW(string lpPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadLibraryW(string lpLibFileName);

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr luaL_newstate();

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void luaL_openlibs(IntPtr L);

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int luaL_loadbuffer(IntPtr L, byte[] buff, UIntPtr sz, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void lua_pushlstring(IntPtr L, byte[] s, UIntPtr len);

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void lua_getfield(IntPtr L, int idx, [MarshalAs(UnmanagedType.LPUTF8Str)] string k);

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern int lua_pcall(IntPtr L, int nargs, int nresults, int errfunc);

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr lua_tolstring(IntPtr L, int idx, out UIntPtr len);

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void lua_settop(IntPtr L, int idx);

    [DllImport("lua51.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern void lua_close(IntPtr L);

    public static string PopLuaString(IntPtr L)
    {
        IntPtr ptr = lua_tolstring(L, -1, out UIntPtr len);
        if (ptr == IntPtr.Zero)
        {
            lua_settop(L, 0);
            return string.Empty;
        }

        int byteCount = checked((int)len.ToUInt64());
        byte[] buffer = new byte[byteCount];
        if (byteCount > 0)
        {
            Marshal.Copy(ptr, buffer, 0, byteCount);
        }
        lua_settop(L, 0);
        return Encoding.UTF8.GetString(buffer);
    }
}
