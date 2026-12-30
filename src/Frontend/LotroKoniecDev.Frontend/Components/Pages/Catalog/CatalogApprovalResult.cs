using Microsoft.AspNetCore.Mvc;

namespace LotroKoniecDev.Frontend.Components.Pages.Catalog;

/// <summary>
/// What an approve that goes out in parts did. The counts are of the answered parts, also when a later part
/// failed with <see cref="Problem"/>.
/// </summary>
internal sealed record CatalogApprovalResult(int Approved, int Skipped, ProblemDetails? Problem)
{
    /// <summary>Every answered part has at least one row, and each row is counted.</summary>
    public bool AnyPartAnswered => Approved + Skipped > 0;
}
