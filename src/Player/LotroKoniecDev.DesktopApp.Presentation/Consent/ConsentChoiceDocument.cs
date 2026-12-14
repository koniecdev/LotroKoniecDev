namespace LotroKoniecDev.DesktopApp.Presentation.Consent;

/// <summary>One box of the question: its value, and when the player last changed it.</summary>
internal sealed record ConsentChoiceDocument(bool Allowed, DateTimeOffset ChangedAt);
