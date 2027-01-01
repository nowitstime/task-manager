#nullable enable
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace TaskManager.Core;

/// <summary>Who signed a program file, if Windows says the signature is good. Works without the internet.</summary>
public static class Signature
{
    private static readonly ConcurrentDictionary<string, string?> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Guid Verify = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Null when there is no signature, or it doesn't match the file. Large files take a moment the first time.</summary>
    public static string? Maker(string path) => Known.GetOrAdd(path, p => InFile(p) ?? InCatalog(p));

    private static string? InFile(string path)
    {
        IntPtr name = Marshal.StringToHGlobalUni(path);
        try
        {
            var file = new FileInfoData { Size = (uint)Marshal.SizeOf<FileInfoData>(), Path = name };
            return Check(1, file);
        }
        finally { Marshal.FreeHGlobal(name); }
    }

    // The files of Windows itself are signed in separate lists, found by the file's hash.
    private static string? InCatalog(string path)
    {
        FileStream stream;
        try { stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        using (stream)
        {
            if (!CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr.Zero, "SHA256", IntPtr.Zero, 0)) return null;
            IntPtr hash = IntPtr.Zero, tag = IntPtr.Zero, name = IntPtr.Zero, list = IntPtr.Zero, catalog = IntPtr.Zero;
            try
            {
                var handle = stream.SafeFileHandle.DangerousGetHandle();
                uint size = 0;
                CryptCATAdminCalcHashFromFileHandle2(admin, handle, ref size, IntPtr.Zero, 0);
                if (size == 0) return null;
                hash = Marshal.AllocHGlobal((int)size);
                if (!CryptCATAdminCalcHashFromFileHandle2(admin, handle, ref size, hash, 0)) return null;
                catalog = CryptCATAdminEnumCatalogFromHash(admin, hash, size, 0, IntPtr.Zero);
                if (catalog == IntPtr.Zero) return null;
                var info = new CatalogFile { Size = (uint)Marshal.SizeOf<CatalogFile>() };
                if (!CryptCATCatalogInfoFromContext(catalog, ref info, 0)) return null;
                byte[] bytes = new byte[size];
                Marshal.Copy(hash, bytes, 0, bytes.Length);
                tag = Marshal.StringToHGlobalUni(Convert.ToHexString(bytes));
                name = Marshal.StringToHGlobalUni(path);
                list = Marshal.StringToHGlobalUni(info.Path);
                return Check(2, new CatalogData
                {
                    Size = (uint)Marshal.SizeOf<CatalogData>(), Catalog = list, Tag = tag, Path = name, File = handle, Hash = hash, HashSize = size, Admin = admin
                });
            }
            finally
            {
                if (catalog != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(admin, catalog, 0);
                CryptCATAdminReleaseContext(admin, 0);
                foreach (IntPtr p in new[] { hash, tag, name, list }) Marshal.FreeHGlobal(p);
            }
        }
    }

    private static string? Check<T>(uint kind, T subject) where T : struct
    {
        IntPtr about = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
        Marshal.StructureToPtr(subject, about, false);
        var data = new TrustData
        {
            Size = (uint)Marshal.SizeOf<TrustData>(), Ui = 2 /* none */, Kind = kind, Subject = about, Action = 1 /* verify */,
            Flags = 0x1000 | 0x10 // use only what is on this PC, so nothing goes over the network
        };
        try
        {
            if (WinVerifyTrust(new IntPtr(-1), Verify, ref data) != 0) return null;
            IntPtr signer = WTHelperGetProvSignerFromChain(WTHelperProvDataFromStateData(data.State), 0, false, 0);
            IntPtr first = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
            if (first == IntPtr.Zero) return null;
            using var certificate = new X509Certificate2(Marshal.ReadIntPtr(first, 8));
            return certificate.GetNameInfo(X509NameType.SimpleName, false) is { Length: > 0 } name ? name : null;
        }
        finally
        {
            data.Action = 2; // close
            WinVerifyTrust(new IntPtr(-1), Verify, ref data);
            Marshal.FreeHGlobal(about);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size; public IntPtr Policy, Sip; public uint Ui, Revocation, Kind; public IntPtr Subject;
        public uint Action; public IntPtr State, Url; public uint Flags, Context; public IntPtr Settings;
    }
    [StructLayout(LayoutKind.Sequential)] private struct FileInfoData { public uint Size; public IntPtr Path, File, Known; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CatalogData
    {
        public uint Size, Version; public IntPtr Catalog, Tag, Path, File, Hash; public uint HashSize; public IntPtr Context, Admin;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CatalogFile { public uint Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path; }

    [DllImport("wintrust.dll")] private static extern int WinVerifyTrust(IntPtr window, in Guid action, ref TrustData data);
    [DllImport("wintrust.dll")] private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
    [DllImport("wintrust.dll")] private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint signer, bool counter, uint index);
    [DllImport("wintrust.dll")] private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);
    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] private static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr system, string hash, IntPtr policy, uint flags);
    [DllImport("wintrust.dll")] private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, IntPtr file, ref uint size, IntPtr hash, uint flags);
    [DllImport("wintrust.dll")] private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, IntPtr hash, uint size, uint flags, IntPtr previous);
    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)] private static extern bool CryptCATCatalogInfoFromContext(IntPtr catalog, ref CatalogFile info, uint flags);
    [DllImport("wintrust.dll")] private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catalog, uint flags);
    [DllImport("wintrust.dll")] private static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);
}
