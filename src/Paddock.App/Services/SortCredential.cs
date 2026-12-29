using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Paddock.App.Services;

internal static class SortCredential
{
    private const string Target = "PADX-CN/DeepSeek/Sort";
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName;
        public nint Comment;
        public long LastWritten;
        public uint Size;
        public nint Blob;
        public uint Persist, AttributeCount;
        public nint Attributes, Alias, User;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string name, uint type, uint flags, out nint pointer);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string name, uint type, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint pointer);

    public static bool Delete() => CredDeleteW(Target, 1, 0) || Marshal.GetLastWin32Error() == 1168;

    public static string? Read()
    {
        if (!CredReadW(Target, 1, 0, out var pointer)) return null;
        try
        {
            var saved = Marshal.PtrToStructure<Credential>(pointer);
            return Marshal.PtrToStringUni(saved.Blob, (int)saved.Size / 2);
        }
        finally { CredFree(pointer); }
    }

    public static bool IsValid(string key) => key.Length is >= 12 and <= 256 &&
        key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    public static bool Save(string key)
    {
        if (!IsValid(key)) return false;
        byte[] bytes = Encoding.Unicode.GetBytes(key);
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var credential = new Credential { Type = 1, TargetName = Target, Size = (uint)bytes.Length,
                Blob = handle.AddrOfPinnedObject(), Persist = 2 };
            return CredWriteW(ref credential, 0);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); handle.Free(); }
    }
}
