using System.Xml.Linq;
using RemoteDeck.Models;

namespace RemoteDeck.Services;

public static class RdmImporter
{
    public record ImportResult(List<ConnectionItem> Connections, List<string> GroupPaths);

    public static ImportResult ImportFromFile(string filePath)
    {
        var doc = XDocument.Load(filePath);
        var connections = new List<ConnectionItem>();
        var groupPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var connElements = doc.Descendants("Connection");
        foreach (var el in connElements)
        {
            var type = el.Element("ConnectionType")?.Value?.Trim() ?? string.Empty;
            var group = el.Element("Group")?.Value?.Trim() ?? string.Empty;

            if (!string.IsNullOrEmpty(group))
                AddGroupHierarchy(group, groupPaths);

            if (type.Equals("Group", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var id = el.Element("ID")?.Value?.Trim();
            if (string.IsNullOrEmpty(id))
                id = Guid.NewGuid().ToString();

            var name = el.Element("Name")?.Value?.Trim() ?? "Unnamed";

            if (type.Equals("RDPConfigured", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("RDP", StringComparison.OrdinalIgnoreCase))
            {
                var url = el.Element("Url")?.Value?.Trim() ?? string.Empty;
                var rdpEl = el.Element("RDP");
                var domain = rdpEl?.Element("Domain")?.Value?.Trim() ?? string.Empty;
                var user = rdpEl?.Element("UserName")?.Value?.Trim() ?? string.Empty;
                var portStr = rdpEl?.Element("Port")?.Value?.Trim();
                var port = int.TryParse(portStr, out var p) && p > 0 ? p : 3389;

                if (string.IsNullOrEmpty(url))
                    continue;

                connections.Add(new ConnectionItem
                {
                    Id = id,
                    Name = name,
                    Host = url,
                    Port = port,
                    Protocol = ProtocolType.RDP,
                    GroupPath = group,
                    Domain = domain,
                    Username = user
                });
            }
            else if (type.Equals("VNC", StringComparison.OrdinalIgnoreCase))
            {
                var vncEl = el.Element("VNC");
                var host = vncEl?.Element("Host")?.Value?.Trim()
                           ?? el.Element("Url")?.Value?.Trim()
                           ?? string.Empty;
                var portStr = vncEl?.Element("Port")?.Value?.Trim();
                var port = int.TryParse(portStr, out var p) && p > 0 ? p : 5900;
                var viewOnly = string.Equals(
                    vncEl?.Element("ViewOnly")?.Value?.Trim(),
                    "true",
                    StringComparison.OrdinalIgnoreCase);

                if (string.IsNullOrEmpty(host))
                    continue;

                connections.Add(new ConnectionItem
                {
                    Id = id,
                    Name = name,
                    Host = host,
                    Port = port,
                    Protocol = ProtocolType.VNC,
                    GroupPath = group,
                    ViewOnly = viewOnly
                });
            }
        }

        return new ImportResult(connections, groupPaths.OrderBy(g => g).ToList());
    }

    private static void AddGroupHierarchy(string groupPath, HashSet<string> set)
    {
        var parts = groupPath.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;
        foreach (var part in parts)
        {
            current = string.IsNullOrEmpty(current) ? part : $"{current}\\{part}";
            set.Add(current);
        }
    }
}
