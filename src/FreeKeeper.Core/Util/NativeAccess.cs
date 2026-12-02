using Microsoft.Win32;

namespace FreeKeeper.Core.Util;

/// <summary>Public doorway to the few native calls other namespaces need.</summary>
internal static class NativeAccess
{
    public static int QueryValue(RegistryKey key, string name, out int type, byte[]? data, ref int size) =>
        Native.RegQueryValueExW(key.Handle, name.Length == 0 ? null : name, IntPtr.Zero, out type, data, ref size);
}
