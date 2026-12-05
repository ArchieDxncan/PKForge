using System.Text.Json;
using PKForge.Infrastructure.GoogleDrive;
using global::Windows.Security.Cryptography;
using global::Windows.Security.Cryptography.DataProtection;

namespace PKForge.App.Platforms.Windows;

/// <summary>
/// The Google sign-in kept on this PC, encrypted for the Windows user (DPAPI, "LOCAL=user"): another
/// user of the PC, or the file copied elsewhere, cannot read it. PKForge runs unpackaged, where MAUI's
/// SecureStorage is not available, so it is kept here instead.
/// </summary>
internal sealed class WindowsGoogleTokenStore(string path) : IGoogleTokenStore
{
    private readonly Lock _gate = new();
    private GoogleAccount? _account;
    private bool _loaded;

    public GoogleAccount? Load()
    {
        lock (_gate)
        {
            if (_loaded) return _account;
            _loaded = true;
            try
            {
                if (!File.Exists(path)) return null;
                var sealedBytes = File.ReadAllBytes(path);
                var plain = new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.CreateFromByteArray(sealedBytes)).AsTask().GetAwaiter().GetResult();
                CryptographicBuffer.CopyToByteArray(plain, out var json);
                _account = JsonSerializer.Deserialize<GoogleAccount>(json);
            }
            catch (Exception error)
            {
                // Another user's file, or a damaged one: signed out, and the player signs in again.
                Services.AppLog.Error("google", "The saved Google sign-in could not be read", error);
                _account = null;
            }
            return _account;
        }
    }

    public void Save(GoogleAccount account)
    {
        lock (_gate)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(account);
            var sealedBuffer = new DataProtectionProvider("LOCAL=user").ProtectAsync(CryptographicBuffer.CreateFromByteArray(json)).AsTask().GetAwaiter().GetResult();
            CryptographicBuffer.CopyToByteArray(sealedBuffer, out var sealedBytes);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, sealedBytes);
            File.Move(temp, path, overwrite: true);
            _account = account;
            _loaded = true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _account = null;
            _loaded = true;
            try { File.Delete(path); }
            catch (IOException error) { Services.AppLog.Error("google", "The Google sign-in file could not be deleted", error); }
        }
    }
}
