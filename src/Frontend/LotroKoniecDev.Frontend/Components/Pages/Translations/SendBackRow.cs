namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>A text the reviewer typed a reason for on the send-back page.</summary>
/// <param name="Name">The row's two numbers, for a page that no longer shows the row itself.</param>
internal sealed record SendBackRow(Guid ProposalId, Guid RowId, string Name, string Reason);
