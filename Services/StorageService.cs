using System.IO;
using System.Text.Json;
using RemoteDeck.Models;

namespace RemoteDeck.Services;

public class StorageService
{
    private readonly string _dataFilePath;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public StorageService()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RemoteDeck");
        Directory.CreateDirectory(appData);
        _dataFilePath = Path.Combine(appData, "connections.json");
    }

    public AppDataStore Load()
    {
        if (!File.Exists(_dataFilePath))
            return new AppDataStore();

        try
        {
            var json = File.ReadAllText(_dataFilePath);
            return JsonSerializer.Deserialize<AppDataStore>(json, JsonOptions) ?? new AppDataStore();
        }
        catch
        {
            return new AppDataStore();
        }
    }

    public void Save(AppDataStore store)
    {
        var json = JsonSerializer.Serialize(store, JsonOptions);
        File.WriteAllText(_dataFilePath, json);
    }

    /// <summary>
    /// Resolves effective credentials for a connection by walking up its GroupPath hierarchy.
    /// </summary>
    public static (string Username, string Domain, string Password) ResolveCredentials(
        ConnectionItem conn, IEnumerable<GroupConfig> groups)
    {
        var username = conn.Username;
        var domain = conn.Domain;
        var password = VaultService.Decrypt(conn.EncryptedPassword);

        if (!string.IsNullOrEmpty(password) && (!string.IsNullOrEmpty(username) || conn.Protocol == ProtocolType.VNC))
            return (username, domain, password);

        var groupMap = groups.ToDictionary(g => g.Path, g => g, StringComparer.OrdinalIgnoreCase);

        // Walk up hierarchy: e.g. "VNC\STIC" -> "VNC"
        var currentPath = conn.GroupPath;
        while (!string.IsNullOrEmpty(currentPath))
        {
            if (groupMap.TryGetValue(currentPath, out var grp))
            {
                if (string.IsNullOrEmpty(username))
                    username = grp.DefaultUsername;
                if (string.IsNullOrEmpty(domain))
                    domain = grp.DefaultDomain;
                if (string.IsNullOrEmpty(password))
                    password = VaultService.Decrypt(grp.EncryptedDefaultPassword);
            }

            var lastSlash = currentPath.LastIndexOf('\\');
            currentPath = lastSlash > 0 ? currentPath[..lastSlash] : string.Empty;
        }

        return (username, domain, password);
    }
}
