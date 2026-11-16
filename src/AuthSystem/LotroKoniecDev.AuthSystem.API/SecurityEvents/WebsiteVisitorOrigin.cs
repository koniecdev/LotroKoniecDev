namespace LotroKoniecDev.AuthSystem.API.SecurityEvents;

/// <summary>
/// Endpoint metadata for the endpoints the website calls for its visitor. Only there does a security
/// event take the visitor's address and browser that the website forwards next to its key (ADR-0054
/// amendment, ADR-0075 §4).
/// </summary>
internal sealed class WebsiteVisitorOrigin
{
    public static WebsiteVisitorOrigin Instance { get; } = new();

    private WebsiteVisitorOrigin()
    {
    }
}
