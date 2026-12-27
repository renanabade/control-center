using System.Xml;
using System.Xml.Linq;

namespace WinControl.Services;

/// <summary>Um aplicativo da TV, ou uma entrada (HDMI, antena).</summary>
public sealed record AppTv(string Id, string Nome, bool Entrada);

public sealed record InfoTv(string Nome, string Mac, bool Ligada);

/// <summary>As respostas da TV Roku (ECP), que vêm em XML.</summary>
public static class RokuXml
{
    public static List<AppTv> Apps(string? xml) => Raiz(xml)?.Elements("app")
        .Where(a => a.Attribute("id") != null && !string.IsNullOrWhiteSpace(a.Value))
        .Select(a => new AppTv(a.Attribute("id")!.Value, a.Value.Trim(), a.Attribute("type")?.Value == "tvin"))
        .ToList() ?? [];

    public static InfoTv? Info(string? xml)
    {
        if (Raiz(xml) is not { } r) return null;
        string De(params string[] nomes) => nomes.Select(n => r.Element(n)?.Value.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";
        // o MAC que acorda a TV é o da placa em uso
        string mac = De("network-type") == "ethernet" ? De("ethernet-mac", "wifi-mac") : De("wifi-mac", "ethernet-mac");
        return new InfoTv(De("user-device-name", "friendly-device-name", "model-name"), mac, De("power-mode") == "PowerOn");
    }

    private static XElement? Raiz(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try { return XDocument.Parse(xml).Root; }
        catch (XmlException) { return null; }
    }
}
