using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using NINA.Core.Utility;

namespace EkosLive.Plugin;

/// <summary>
/// The plugin's settings, kept for the Windows user in
/// %LOCALAPPDATA%\NINA\EkosLive\settings.json, outside the plugin folder so
/// updates keep them. The password is encrypted for the Windows user (DPAPI).
/// </summary>
public sealed class PluginSettings
{
    public string Server { get; set; } = "https://ekoslive.com";
    public string Username { get; set; } = "";
    public string Observatory { get; set; } = "";
    /// <summary>DPAPI-protected password, base64.</summary>
    public string ProtectedPassword { get; set; } = "";
    /// <summary>Connect when NINA starts, if a password is saved.</summary>
    public bool AutoConnect { get; set; } = true;

    /// <summary>EkosLive cloud storage, turned on and off on the website.</summary>
    public bool CloudEnabled { get; set; }
    /// <summary>This PC's ID. EkosLive links the PC to an observatory by it.</summary>
    public string MachineId { get; set; } = "";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("EkosLive NINA plugin");

    public static string FilePath => Path.Combine(CoreUtil.APPLICATIONTEMPPATH, "EkosLive", "settings.json");

    public static PluginSettings Load()
    {
        PluginSettings settings;
        try
        {
            settings = File.Exists(FilePath)
                ? JsonSerializer.Deserialize<PluginSettings>(File.ReadAllText(FilePath)) ?? new PluginSettings()
                : new PluginSettings();
        }
        catch (Exception ex)
        {
            Logger.Error($"EkosLive: could not read {FilePath}: {ex.Message}");
            settings = new PluginSettings();
        }

        if (string.IsNullOrEmpty(settings.MachineId))
        {
            settings.MachineId = SystemMachineId() ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            settings.Save();
        }
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public bool HasPassword => !string.IsNullOrEmpty(ProtectedPassword);

    public void SetPassword(string password) =>
        ProtectedPassword = string.IsNullOrEmpty(password)
            ? ""
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), Entropy, DataProtectionScope.CurrentUser));

    public string GetPassword()
    {
        if (!HasPassword) return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ProtectedPassword), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex)
        {
            // Another Windows user, or a copied settings file.
            Logger.Warning($"EkosLive: the saved password can't be read: {ex.Message}");
            return "";
        }
    }

    /// <summary>
    /// The Windows MachineGuid, without dashes. The EkosLive NINA bridge uses
    /// the same value, so a PC moving from the bridge keeps its observatory.
    /// </summary>
    private static string? SystemMachineId()
    {
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            var guid = key?.GetValue("MachineGuid") as string;
            return string.IsNullOrEmpty(guid) ? null : guid.Replace("-", "").ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }
}
