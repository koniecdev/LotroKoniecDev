namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;

/// <summary>
/// What a test needs to use an account it made.
/// </summary>
internal sealed record TestAccount(string Username, string Email, string Password);
