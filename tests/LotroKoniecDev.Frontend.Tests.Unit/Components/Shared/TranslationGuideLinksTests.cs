using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Shared;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Shared;

/// <summary>The line that links the translators' wiki pages (#1579). The page tests only check where it sits.</summary>
public sealed class TranslationGuideLinksTests : BunitContext
{
    [Fact]
    public void Render_Always_LinksTheTranslationRulesAndTheGlossaryInANewTab()
    {
        IRenderedComponent<TranslationGuideLinks> component = Render<TranslationGuideLinks>();

        IElement line = component.Find("p.guide-links");
        line.TextContent.Trim().ShouldStartWith("Przed tłumaczeniem przeczytaj:");
        IHtmlCollection<IElement> links = line.QuerySelectorAll("a");
        links.Length.ShouldBe(2);
        links[0].TextContent.ShouldBe("Zasady tłumaczenia");
        links[0].GetAttribute("href").ShouldBe("https://github.com/koniecdev/LotroKoniecDev/wiki/Zasady-t%C5%82umaczenia");
        links[0].GetAttribute("target").ShouldBe("_blank");
        links[0].GetAttribute("rel").ShouldBe("noopener");
        links[1].TextContent.ShouldBe("Słownik");
        links[1].GetAttribute("href").ShouldBe("https://github.com/koniecdev/LotroKoniecDev/wiki/S%C5%82ownik");
        links[1].GetAttribute("target").ShouldBe("_blank");
        links[1].GetAttribute("rel").ShouldBe("noopener");
    }

    [Fact]
    public void Render_Always_HidesTheSeparatorFromScreenReadersAndKeepsItWithTheGlossaryLink()
    {
        IRenderedComponent<TranslationGuideLinks> component = Render<TranslationGuideLinks>();

        IElement separator = component.Find("p.guide-links span");
        separator.GetAttribute("aria-hidden").ShouldBe("true");
        separator.TextContent.ShouldBe(" · ");
        separator.NextSibling.ShouldNotBeNull().NodeType.ShouldBe(NodeType.Element);
        separator.NextElementSibling.ShouldNotBeNull().GetAttribute("href")
            .ShouldBe("https://github.com/koniecdev/LotroKoniecDev/wiki/S%C5%82ownik");
    }
}
