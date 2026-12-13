namespace Portage.Core;

public interface ICompanySession : IDisposable
{
    /// <summary>Sends one complete qbXML request document and returns the raw response XML.</summary>
    string ProcessRequest(string requestXml);
}
