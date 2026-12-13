using System.Xml;

namespace Portage.Core;

internal static class RequestXml
{
    /// <summary>Far beyond any real reply (requests are paged at 100 records); larger means something is wrong.</summary>
    private const int MaxResponseChars = 64 * 1024 * 1024;

    /// <summary>The request envelope (with a space before the attribute list even when it is empty).</summary>
    public static string BuildQuery(string type, string attributes, string body) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><?qbxml version=\"" + HostInfo.XmlVersion + "\"?><QBXML><QBXMLMsgsRq onError=\"stopOnError\">" +
        $"<{type}QueryRq {attributes}>{body}</{type}QueryRq></QBXMLMsgsRq></QBXML>";

    /// <summary>Returns the response element (<c>QBXML/QBXMLMsgsRs</c>'s first child) of a reply.</summary>
    public static XmlElement Parse(string? response)
    {
        if (string.IsNullOrEmpty(response))
            throw new BadResponseException("QuickBooks sent an empty reply.", 0);
        if (response.Length > MaxResponseChars)
            throw new BadResponseException($"QuickBooks sent a reply of {response.Length:N0} characters, far larger than expected.", response.Length);

        var doc = new XmlDocument();
        try
        {
            doc.LoadXml(response);
        }
        catch (XmlException ex)
        {
            throw new BadResponseException($"QuickBooks sent a reply that is not valid XML ({ex.Message})", response.Length, ex);
        }
        return doc.SelectSingleNode("/QBXML/QBXMLMsgsRs")?.FirstChild as XmlElement
            ?? throw new BadResponseException("QuickBooks sent a reply without a response element.", response.Length);
    }
}
