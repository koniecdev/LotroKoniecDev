using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;

/// <summary>What a save sends in <c>If-Match</c> from a page that showed this text (#1589).</summary>
internal static class SeenTextTags
{
    public static IReadOnlyList<EntityTagHeaderValue> Of(string? shownText) =>
        [new EntityTagHeaderValue(TranslatedTextETag.Of(shownText))];
}
