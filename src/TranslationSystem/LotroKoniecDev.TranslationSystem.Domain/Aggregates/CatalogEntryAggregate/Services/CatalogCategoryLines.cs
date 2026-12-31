using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

/// <summary>
/// The names we place by hand, because no data of the game says which name is a zone (spec 0008). A name with a
/// colon mostly needs no line: <see cref="CatalogCategoryPlaces"/> places it by the text before the colon. The names
/// of quests and deeds are together, because none has two places.
/// </summary>
internal static class CatalogCategoryLines
{
    /// <summary>The zones with a category of their own name.</summary>
    public static IReadOnlyList<string> Zones { get; } =
    [
        "Angmar",
        "Azanulbizar",
        "Bree-land",
        "Broadacres",
        "Brown Lands",
        "Cardolan",
        "Crown of Hamât",
        "East Wall",
        "Eastern Rohan",
        "Eastfold",
        "Eaves of Fangorn",
        "Edoras",
        "Enedwaith",
        "Entwash Vale",
        "Eorlsmead",
        "Erebor",
        "Ered Luin",
        "Eregion",
        "Eryn Lasgalen",
        "Evendim",
        "Fangorn",
        "Forochel",
        "Great River",
        "Hytbold",
        "Kingstead",
        "Limlight Gorge",
        "Lone-lands",
        "Lothlórien",
        "March of the King",
        "Minas Tirith (After Battle)",
        "Mirkwood",
        "Misty Mountains",
        "Mordor Besieged",
        "Norcrofts",
        "North Downs",
        "North Ithilien",
        "Osgiliath (After Battle)",
        "Parth Celebrant",
        "Pelennor (After Battle)",
        "Rise of Isengard",
        "Rushgore",
        "Shire",
        "Stonedeans",
        "Strongholds of the North",
        "Sutcrofts",
        "Swanfleet",
        "Swanfleet & Cardolan",
        "The Angle",
        "The Cape of Umbar",
        "The Dale-lands",
        "The Dead Marshes",
        "The North Wold",
        "The Shield Isles",
        "The Wold",
        "Thinglad",
        "Trollshaws",
        "Wailing Hills",
        "Western Rohan",
        "Westfold",
        "Yondershire"
    ];

    /// <summary>The categories that belong to a zone with another name.</summary>
    public static IReadOnlyDictionary<string, string> ZonesOfOtherNames { get; } = new Dictionary<string, string>
    {
        ["Defending the Umbar-môkh"] = "Umbar-môkh",
        ["Draugardh Bounty"] = "Draugardh",
        ["Eastern King's Gondor"] = "King's Gondor",
        ["Gorgoroth"] = "Mordor",
        ["Healing the Ikorbân Valley"] = "Ikorbân Valley",
        ["Ikorbân Valley Bounty"] = "Ikorbân Valley",
        ["Mûr Ghala Bounty"] = "Mûr Ghala",
        ["Restoring Draugardh"] = "Draugardh",
        ["Restoring Mûr Ghala"] = "Mûr Ghala",
        ["Restoring the North"] = "Strongholds of the North",
        ["Southern Mirkwood"] = "Mirkwood",
        ["The Fortunes of Umbar Baharbêl"] = "Umbar Baharbêl",
        ["The Grey Mountains"] = "Dwarf-holds",
        ["Umbar-môkh Weekly Quests"] = "Umbar-môkh",
        ["Western King's Gondor"] = "King's Gondor"
    };

    /// <summary>The categories that are no zone. The last group holds the names we left there on purpose.</summary>
    public static IReadOnlyDictionary<CatalogCategoryGroup, IReadOnlyList<string>> NamesOfOtherGroups { get; } =
        new Dictionary<CatalogCategoryGroup, IReadOnlyList<string>>
        {
            [CatalogCategoryGroup.Story] =
            [
                "...and the Verses of Victory",
                "Angmar Reborn",
                "Epic",
                "Introduction",
                "Tales of the Kindred",
                "Tales of the Mines of Moria",
                "Tales of the Shadows of Angmar",
                "The Ballad of Bingo Boffin",
                "The Black Book of Mordor",
                "The Lay of Rust and Rime",
                "The Legacy of Durin and the Trials of the Dwarves",
                "The Rangers' Offensive",
                "The Song of Waves and Wind",
                "Wrath and Ruin"
            ],
            [CatalogCategoryGroup.Instances] =
            [
                "Agoroth, the Narrowdelve",
                "Amdân Dammul, the Bloody Threshold",
                "Annúminas",
                "Ashes and Stars",
                "Ashes of Osgiliath",
                "Barad Gúlaran",
                "Carn Dûm",
                "Caverns of Thrumfall",
                "Corsairs of Umbar",
                "Draugardh Instances",
                "Fornost",
                "Garth Agarwen",
                "Glimmerdeep",
                "Great Barrows",
                "Gundabad: Depths of the Mountain-hold",
                "Gwathrenost, the Witch-king's Citadel",
                "Helegrod",
                "In Their Absence",
                "Kingdoms of Harad",
                "Mines of Moria",
                "Mûr Ghala Instances",
                "Osgiliath",
                "Sagroth, Lair of Vermin",
                "Sant Lhoer, the Poison Gardens",
                "Sarch Vorn, the Black Grave",
                "Scourge of Khazad-dûm",
                "Shadows of Angmar",
                "Shakalush, the Stair Battle",
                "Thaurisgar, the Vile Apothecary",
                "The Anvil of Winterstith",
                "The Battle of Pelennor",
                "The Court of Seregost",
                "The Depths of Mâkhda Khorbo",
                "The Legacy of Morgoth",
                "The Mountain-hold",
                "The Plateau of Gorgoroth",
                "The Rift of Nûrz Ghâshu",
                "The Road to Erebor",
                "The Secret Stone Returns",
                "The War of Three Peaks",
                "Thikil-gundu",
                "Tower of Dol Guldur",
                "Umbar",
                "Urugarth",
                "West Rohan Resource Instances",
                "Woe of the Willow"
            ],
            [CatalogCategoryGroup.Missions] =
            [
                "Delving"
            ],
            [CatalogCategoryGroup.ClassesAndRaces] =
            [
                "Beorning",
                "Brawler",
                "Burglar",
                "Captain",
                "Champion",
                "Class",
                "Dwarf",
                "Elf",
                "Guardian",
                "High Elf",
                "Hobbit",
                "Human",
                "Hunter",
                "Lore-master",
                "Mariner",
                "Minstrel",
                "Race & Social",
                "River Hobbit",
                "Rune-keeper",
                "Stout-axe",
                "Warden"
            ],
            [CatalogCategoryGroup.Factions] =
            [
                "Agarnaith Allegiance Quests",
                "Dor Amarth Allegiance Quests",
                "Gundabad Allegiance Quests",
                "Lhingris Allegiance Quests",
                "Reputation",
                "Talath Úrui Allegiance Quests",
                "Udûn Allegiance Quests"
            ],
            [CatalogCategoryGroup.Crafting] =
            [
                "Draugardh Crafting"
            ],
            [CatalogCategoryGroup.Festivals] =
            [
                "Anniversary Event",
                "Farmers Faire",
                "Festival",
                "Frostbluff",
                "Harvest Festival",
                "Hobnanigans",
                "Spring Festival"
            ],
            [CatalogCategoryGroup.PvP] =
            [
                "Ettenmoors",
                "Ettenmoors Cultivation",
                "Grimwood",
                "Grothum",
                "Hoarhallow",
                "Isendeep Mine",
                "Lugazag",
                "Osgiliath: Shrak Mauruk",
                "Tol Ascarnen",
                "Tírith Rhaw"
            ],
            [CatalogCategoryGroup.Other] =
            [
                "Birding",
                "Bounder's Bounty",
                "Common",
                "Discovering the Descendant",
                "Fishing",
                "Herbalism",
                "Housing",
                "Level Up",
                "Neighbour",
                "Neighbours",
                "Roving Threats",
                "Special",
                "Task"
            ]
        };

    /// <summary>How a name of a group that is no zone can begin.</summary>
    public static IReadOnlyList<(string Beginning, CatalogCategoryGroup Group)> Beginnings { get; } =
    [
        ("Epic - ", CatalogCategoryGroup.Story),
        ("Before the Shadow,", CatalogCategoryGroup.Story),
        ("Blood of Azog", CatalogCategoryGroup.Story),
        ("Dungeons of ", CatalogCategoryGroup.Instances),
        ("Legendary ", CatalogCategoryGroup.Instances),
        ("Raid: ", CatalogCategoryGroup.Instances),
        ("Return to Carn Dûm", CatalogCategoryGroup.Instances),
        ("Mission", CatalogCategoryGroup.Missions),
        ("Skirmish", CatalogCategoryGroup.Missions),
        ("Epic Battles - ", CatalogCategoryGroup.Missions),
        ("Allegiance: ", CatalogCategoryGroup.Factions),
        ("Craft", CatalogCategoryGroup.Crafting),
        ("Midsummer", CatalogCategoryGroup.Festivals)
    ];
}
