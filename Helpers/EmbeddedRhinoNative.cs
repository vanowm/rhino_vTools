using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Rhino;

namespace vTools;

internal static class EmbeddedRhinoNative
{
  // Existing resource and cache names remain compatible with the packaged Sweep2 component.
  private const int Rhino8HostMajor = 8; // Rhino 8 C++ SDK ABI.
  private const int Rhino9HostMajor = 9; // Rhino 9 C++ SDK ABI.
  private const string LibraryName = "vTools.Sweep2.Native.dll"; // Embedded component filename for both supported hosts.
  private const string CacheFolder = "Sweep2Native"; // Relative per-user cache directory, versioned by content hash.
  private static readonly Lazy<nint> Library = new(Load);

  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  private delegate int HostMajorFunction();

  internal static bool IsSupportedHost => RhinoApp.ExeVersion is Rhino8HostMajor or Rhino9HostMajor;
  internal static bool IsAvailable => IsSupportedHost && Library.Value != 0;

  internal static T? TryBind<T>(string name) where T : Delegate =>
    IsAvailable && NativeLibrary.TryGetExport(Library.Value, name, out var export)
      ? Marshal.GetDelegateForFunctionPointer<T>(export) : null;

  private static nint Load()
  {
    nint library = 0;
    try
    {
      using var resource = typeof(EmbeddedRhinoNative).Assembly.GetManifestResourceStream(LibraryName)
        ?? throw new InvalidOperationException("The embedded Rhino C++ resource is missing.");
      using var contents = new MemoryStream();
      resource.CopyTo(contents);
      var bytes = contents.ToArray();
      var hash = SHA256.HashData(bytes);
      var local = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
      if (string.IsNullOrWhiteSpace(local))
        throw new InvalidOperationException("The local application data folder is unavailable.");
      var directory = Path.Combine(local, "vTools", CacheFolder, Convert.ToHexString(hash));
      var path = Path.Combine(directory, LibraryName);
      if (!Matches())
      {
        Directory.CreateDirectory(directory);
        var pending = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        try
        {
          File.WriteAllBytes(pending, bytes);
          try { File.Move(pending, path, overwrite: true); }
          catch (IOException) when (Matches()) { } // Another Rhino instance may already have loaded this build.
        }
        finally { File.Delete(pending); }
      }

      library = NativeLibrary.Load(path);
      var host = Marshal.GetDelegateForFunctionPointer<HostMajorFunction>(NativeLibrary.GetExport(library, "VToolsSweep2_HostMajor"))();
      if (host != RhinoApp.ExeVersion)
        throw new InvalidOperationException($"The C++ component was built for Rhino {host}, not Rhino {RhinoApp.ExeVersion}.");
      return library;

      bool Matches()
      {
        if (!File.Exists(path))
          return false;
        using var installed = File.OpenRead(path);
        return installed.Length == bytes.LongLength && SHA256.HashData(installed).AsSpan().SequenceEqual(hash);
      }
    }
    catch (Exception ex)
    {
      if (library != 0)
        NativeLibrary.Free(library);
      Log.Write("RhinoNative", $"Could not load the embedded C++ component: {ex}");
      return 0;
    }
  }
}
