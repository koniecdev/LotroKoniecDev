# LOTRO Companion data model — game-object records & the `(FileId, GossipId)` join

**Date:** 2026-07-06 · **Status:** empirically verified (code + published data + live local export)
**Sources:** LotroCompanion GitHub org (local shallow clones: `~/RiderProjects/LotroCompanionOrg/`),
downloaded app `~/Downloads/lotro-companion-24.9.0.48.5/` (data = Update 48.5),
downloaded legacy dataset `~/Downloads/lotro-lore-database-SoABook11-4.0.1/` (same toolchain,
Echoes-of-Angmar Book 11 content), our live `data/exported.txt` (792,509 rows, game 48.7).
**Feeds:** spec 0008 (game-content catalog layer), supersedes the research premise of old ticket #30.

## TL;DR — the verdict

**LOTRO Companion's published data preserves our exact translation-row identity.** Every
translatable field that Companion writes for a game object (quest, deed, item, NPC, …) is the literal string
token **`key:<tableId>:<tokenId>`**, where `tableId` **is our `FileId`** (0x25-band DAT text-table
id, decimal) and `tokenId` **is our `GossipId`**. A deterministic, zero-heuristic join between
their per-object structure and our flat `Translations` table exists in both directions. No string
matching, no running their Java pipeline — parsing their XML is enough. Companion does not write every text
of an object, though: see "Where `quests.xml` holds texts, and which texts it does not name" below.

## Who they are, which repos matter

LOTRO Companion is a mature Java desktop app ("apka-wiki": character planner + lore compendium)
by Damien Morcellet (`dmorcellet`), org `github.com/LotroCompanion` (19 repos). Relevant:

| Repo | Role | Relevance |
|---|---|---|
| **`lotro-data`** | **The published dataset itself** — `lore/*.xml` + `lore/labels/{de,en,es,fr,ru,zh}/` (`zh` since 2026-11-02, Update 50) + `lore/enums/`. Git history shows updates **within days of every LOTRO patch** (e.g. "Updated for Update 48.8" extracted 2026-07-01; Russian labels v335 2026-07-04). | **Primary data source for us** |
| **`lotro-tools`** | The DAT→XML extraction pipeline (quest/deed loaders, the i18n label writer — the code that generates the `key:T:K` tokens). | Evidence + role taxonomy |
| **`lotro-core`** | Data-access library (XML schema constants, runtime label resolution). | Schema reference |
| `lotro-items-db`, `lotro-maps-db` | Items and maps live in separate repos (per `lotro-data/README.txt`). | `items.xml` is the source of the catalog's items (#374). The maps are not used |
| `lotro-dat-utils` | **Closed-source** (`com.dam.delta4j:delta-lotro-dat-utils`, not on GitHub/Maven Central) — their DAT parser. API reconstructable from call sites; irrelevant to us (we have our own DAT layer). | None |

**No repo carries a LICENSE file.** The underlying texts are SSG's game content; the community
convention is goodwill + attribution (RU/ES communities contribute label drops back upstream).

## The data model (verified on Update 48.5 app data + lotro-data master)

Two parallel trees, both language-neutral keyed:

1. **Structural game-object XML** — `lore/quests.xml`, `deeds.xml`, `items.xml`, … One record per
   game object, identified by its **DID** (`id="1879048195"`, 0x70-band). Human-readable English is
   inlined for convenience (`name=`, `npcName=`, `itemName=`); every translatable field it writes is a
   **`key:<FileId>:<GossipId>` token** in attributes such as `rawName`, `description`, bestower
   `text`, `objective[@index]/text`, `dialog/text`, `progressOverride`, `billboardOverride`,
   `questArc`, `pluralName`, `loreInfo`, NPC `title`, emote `description`.
2. **Label files** — `lore/labels/<locale>/<set>.xml` (`de,en,es,fr,ru`, and `zh` since 2026-11-02 — **no `pl`**): flat
   `<label key="…" value="…"/>` lists resolving those tokens per locale. **Identical key sets in
   every locale** (216,563 labels in each `labels/*/quests.xml`). Two key forms coexist: the raw
   object DID (object *names* only — a convenience alias) and the verbatim `key:T:K` string
   (everything, including names via `rawName`).

Canonical example (`lore/quests.xml`, trimmed):

```xml
<quest id="1879048195" name="The Bird and Baby" rawName="key:620767095:228870261"
       category="22" level="7" description="key:620767095:54354734">
  <bestower npcId="1879048194" npcName="Carlo Blagrove" text="key:620767095:218649169"/>
  <objectives>
    <objective index="1" text="key:620767095:94621393">
      <dialog npcId="1879048194" npcName="Carlo Blagrove" text="key:620767095:218649170"/>
      <compoundEvent>
        <npcTalk progressOverride="key:620767095:22075073" npcId="1879048194" …/>
        <externalInventoryItem progressOverride="key:620767095:22075074"
                               itemId="1879062158" itemName="Yellowed Recipe" …/>
      </compoundEvent>
    </objective>
  </objectives>
  <rewards><money copper="90"/><XP quantity="118"/><object id="1879051637" …/></rewards>
</quest>
```

A third indirection exists for **enum-coded metadata**: `category="22"` →
`lore/enums/QuestCategory.xml` maps code 22 to `name="key:620757000:…"` → resolved in
`labels/en/enum-QuestCategory.xml`. Region/territory/area names in `geoAreas.xml` are inline
strings (not tokens).

**Quests and deeds have a category list each** (checked 2026-12-28 at `cc65135`, for #365): `QuestCategory`
and `DeedCategory`. The same number means different things in them: 22 is "Shire" for quests and "Moria Upper
Levels" for deeds. The file name tells the lists apart: inside, `DeedCategory.xml` calls itself
`AccomplishmentUITab`.
- **Some codes share a key.** Quest codes 200 and 201 are both "Fangorn", and four more pairs do the same. A
  lookup from the key back to one code would lose names.
- **One code has no name.** Quest code 174 holds the plain text `Rohan_East` instead of a key, and no quest uses
  it. Companion would show that text. The catalog keeps the number, because the text is no English name.
- **`quests.xml` and `deeds.xml` each exist seven times** in `lore/`: the data file, and one label file of the
  same name for each of the six languages.

## Code evidence — where the token comes from

Their DAT reader hands every string-valued game-object property to the loaders as a
`TableEntryStringInfo { int getTableId(); int getTokenId(); }` (the raw reference is **never
discarded**). The label key writer is `lotro-tools`
`…/tools/extraction/utils/i18n/I18nUtils.java:295-300`:

```java
private String getKey(TableEntryStringInfo stringInfo)
{
  int tableId=stringInfo.getTableId();
  int tokenId=stringInfo.getTokenId();
  return "key:"+tableId+":"+tokenId;
}
```

`QuestsLoader.java:112-118` wires it: `Quest_Name` → DID-keyed label **plus** `rawName` =
`key:T:K`; `Quest_Description` → `key:T:K`; `DatObjectivesLoader.java:145-154` does objectives
(`Quest_ObjectiveDescription`, `Quest_ObjectiveProgressOverride`, …). One label XML per locale per
set is written by `LabelsStorage.saveLabels`. Missing per-locale strings fall back to the English
value under the same key — which is why key sets are byte-identical across locales.

## Empirical join proof (three independent probes)

1. **Their labels ⇔ our export, same coordinates:** `labels/en/quests.xml`
   `key:620757029:218649169` ("'While both you and I have seen five Nazgûl…") and
   `key:620757029:228870261` ("Book 1, Chapter 5: The Other Riders") match our `exported.txt`
   rows `620757029||218649169||…` / `620757029||228870261||…` **character-for-character**
   (their `&#10;` ≡ our `\n` escape). `620757029 = 0x25000025`.
2. **Their structural tokens ⇔ our live export (48.5 data vs 48.7 game):**
   `key:620767095:228870261` → `The Bird and Baby` (quest name), `key:620767095:54354734` →
   `Carlo Blagrove, innkeeper of The Bird and Baby…` (description), `key:620767095:94621393` →
   objective 1 text, `key:620767446:54354734` → deed "Lore of the Blade" description — all found
   at exactly those `(FileId, GossipId)` pairs in our 792,509-row export.
3. **Locale stability:** the same key resolves to RU/FR/DE text in the respective label files —
   keys derive from DAT tokens, not from English content, so they survive rewordings.

## Record inventory per kind (app data, Update 48.5)

| File | Size | Elements | Token-bearing fields (counts where sampled) |
|---|---|---|---|
| `items.xml` | 72.5 MB | 149,710 `<item>` | `description`, `pluralName`, `descriptionOverride`, `label` (counted below for Update 50.3) |
| `quests.xml` | 34.1 MB | 14,974 `<quest>` | `text` (93,996), `progressOverride` (50,001), `rawName` (14,974), `description` (14,643), `questArc` (1,580), `billboardOverride` (644) |
| `deeds.xml` | 5.6 MB | 5,394 `<deed>` | `rawName`, `description`, `progressOverride`, `loreInfo` (~39k token labels) |
| `skills.xml` | 6.3 MB | 11,486 | descriptions |
| `mobs.xml` | 5.3 MB | 20,017 | names/titles — no tokens, see the 2026-12-24 check below |
| `NPCs.xml` | 1.06 MB | 16,274 | `title` tokens |
| `traits.xml` | 1.2 MB | 3,847 | descriptions |
| `titles.xml` | 0.52 MB | 3,056 | 6,112 token labels |
| `factions.xml` | 0.12 MB | 105 | descriptions |
| `dungeons.xml` | 0.19 MB | 1,295 | names/descriptions — no tokens, see the 2026-12-24 check below |
| `geoAreas.xml` | 66 KB | 7 regions / 86 territories / 674 areas | **inline names, no tokens** |
| `emotes.xml` | 29 KB | 270 | `description` tokens |
| + ~75 more | | | recipes 7,753 (no tokens, see the 2026-12-24 check below), effects 6,733, sets 2,173, vendors 1,437, landmarks 2,733, … |

Quests + deeds alone ≈ **215k token references** over ~20k records. Our export has ~792k rows —
Companion's lore files cover the *object-anchored* subset (quest/deed/item/… texts); pure UI/
system strings remain uncovered by design. Even that subset has gaps (counted 2026-12-25, below).

## DID uniqueness and token coverage (checked 2026-12-24, for ADR-0086)

Counted: the 87 files directly in `lore/` of `LotroCompanion/lotro-data` at
`b843503d2f66153d7a20493a2e45c0e8b94f8556` (2026-12-19), plus `items.xml` of
`LotroCompanion/lotro-items-db` at `be343c5ae17d455fa8c0bec74ab2a570fd5522a4` (2026-12-09, Update 50.4).
30 of these files hold text tokens, 375,290 in total. 53 of the 71 files in `lore/enums/` hold 4,624
more tokens. They are keyed by `code` and serve only as category names.

**Inside one file no DID repeats. Across files it can.** In the source files 2,505 ids are in two
lists: every bird and every consumable is also an item, because Companion builds both lists from its
items. Counting only records with texts, which is what becomes an entry, 947 ids name two entries (470
birds, 477 consumables). Example: 1879487540 is the bird "Jackdaw" and the item "Jackdaw". No other two
files with tokens share an id. A kind and a DID together always name one entry.

**Where the DID is.** `key` in `items.xml`; `identifier` in birds, consumables, crafting, hobbies,
legacies, perks, skills and traits; `id` in the other 17 files. In `relics.xml` the record is
`category/relic`, one level deeper than in the other files. The ids run from 0x70000001 to 0x7007811B.

**Many tokens sit on elements inside the record**, so a reader of the record's own attributes misses
them. The last column of the table counts them. In consumables, relics, traitTrees, legacies, pvp and
non_imbued_legacies no record carries a token of its own.

**1,036 records with a DID and texts have no `name`:** effects 519, emotes 276, houses 211, items 14,
traitTrees 13, legacies 2, titles 1. The items carry an empty `name=""`, and in the other files the
attribute is missing, so a mapper checks for a blank value too. Every quest and every deed has a name. Emotes carry a `command` and
houses an `address` instead. In emotes, housing, traitTrees and legacies no record with texts has a
name. In `races.xml` the `name` is a text token, and the English name is in `legacyLabel`.

**A `level` below zero is a code.** `ChallengeLevel.java` in `lotro-core` defines `-1` as "Character Level"
and `-2` as "Skirmish Level". In the local files of Update 50.3 (`lotro-data` at `cc65135`) 1,640 of 15,489
quests have `-1` and 640 have `-2`. No deed has one.

**Sizes.** The longest name has 175 characters (`titles.xml`), the longest English category label 82, and
the longest name of an attribute that holds a token 19. Some names hold a line feed (781 sets, 378 items).

| File | Records with a DID | With texts | Tokens | Of them on inner elements |
|---|---|---|---|---|
| quests | 15,499 | 15,499 | 183,238 | 150,995 |
| items | 152,275 | 65,948 | 108,167 | 3,307 |
| deeds | 5,536 | 5,536 | 36,776 | 25,953 |
| effects | 26,704 | 12,770 | 17,398 | 6,588 |
| skills | 13,684 | 4,938 | 7,172 | 0 |
| titles | 3,153 | 3,153 | 6,306 | 0 |
| traits | 3,955 | 3,273 | 5,736 | 555 |
| NPCs | 16,941 | 4,122 | 4,122 | 0 |
| privateEncounters | 1,573 | 1,568 | 1,568 | 0 |
| sets | 2,223 | 956 | 1,280 | 1,167 |
| factions | 108 | 108 | 875 | 767 |
| consumables | 2,035 | 508 | 763 | 763 |
| birds | 470 | 470 | 470 | 0 |
| emotes | 276 | 276 | 276 | 0 |
| housing | 3,473 | 211 | 211 | 0 |
| relics | 706 | 147 | 187 | 187 |
| perks | 45 | 45 | 45 | 0 |
| traitTrees | 17 | 13 | 39 | 39 |
| races | 8 | 8 | 31 | 15 |
| rewardsTracks | 29 | 29 | 29 | 0 |
| crafting | 17 | 17 | 17 | 0 |
| classes | 12 | 12 | 12 | 0 |
| allegiances | 12 | 7 | 7 | 0 |
| monsterClasses | 7 | 7 | 7 | 0 |
| hobbies | 2 | 2 | 4 | 0 |
| legacies | 344 | 2 | 2 | 2 |
| travelsMap | none of their own | 396 | 396 | 0 |
| nationalities | none of their own | 29 | 81 | 0 |
| pvp | none of their own | 3 | 42 | 42 |
| non_imbued_legacies | none of their own | 8 | 33 | 33 |

**In the last four files the records with texts have no id of their own** (552 tokens together). Some
carry another object's id: 351 of 396 `travelsMap` records name an NPC, 28 of 29 nationalities name a
title, and 3 of the 8 `non_imbued_legacies` records name an effect and an imbued legacy. These files are
not in the catalog (owner decision of 2026-12-24 on #375).

## Where `quests.xml` holds texts, and which texts it does not name (checked 2026-12-25, for #364)

Counted: `lore/quests.xml` and `lore/deeds.xml` of `lotro-data` at
`b843503d2f66153d7a20493a2e45c0e8b94f8556`, against our own export of Update 50.3.

**The places.** 183,238 tokens in 15,499 quests, none of them malformed. 1,580 are `questArc`, the name of
a story line that many quests share, so 181,658 are texts of quests:

| Place in the record | Tokens |
|---|---|
| `@rawName` / `@description` | 15,499 / 15,164 |
| `bestower/@text` | 14,957 |
| `objectives/objective/@text` | 43,738 |
| `objectives/objective/@progressOverride` / `@billboardOverride` | 2,053 / 650 |
| `objectives/objective/dialog/@text` | 36,462 |
| `progressOverride` on `compoundEvent` itself | 3,203 |
| `progressOverride` in an objective's own `failureConditions` | 609 |
| `progressOverride` on other elements inside an objective | 46,082 |
| `progressOverride` in `objectives/failureConditions`, outside every objective | 524 |
| `endDialog/@text` | 999 |
| `completionComment/text/@text` | 1,718 |

- **`endDialog` is not the end of the quest.** It is the line said when the player leaves the instance
  (`DatRolesLoader.java`, dispenser action 5, `LeaveInstance`). All 997 quests that have one are instanced.
- **A failure text outside every objective stands before objective 1** in the file. It belongs to a condition
  that fails the whole quest, such as "The Prancing Pony must survive the battle".
- An objective always has an `index`, and a quest can hold the same token twice (1879230418 does).
- The writer of the file can also put plain text where a token belongs (`I18nUtils.getStringProperty`), and
  an empty value on `compoundEvent` (`ObjectivesXMLWriter`), when the game's text is empty. No quest and no
  deed has either today.

**The gap.** The game keeps the texts of one quest in one text file of its own: all 181,658 texts have the same
`FileId` as the `rawName` of their quest. The 15,499 quests use 15,497 files, and none of them is shared with a deed.
Compared by those files, Companion does not name every text:

| | Rows in their files | Named by Companion | Not named |
|---|---|---|---|
| Quests | 268,221 | 181,391 | 86,830 (32%), in 13,453 files |
| Deeds | 41,727 | 36,764 | 4,963 (12%), in 994 files |

- "The Bird and Baby" (file 620767095) has 9 rows, and the XML names 7. Missing are 136263297 "Collected the
  yellowed recipe" and 218649171, a spoken line.
- 9,945 of the 86,830 need no Polish by our own rule (`NothingToTranslateRule`), so about 76,900 do.
- One known cause: Companion reads the game property `QuestEvent_BillboardProgressOverride` into a variable
  it never uses (`DatObjectivesLoader.java`). The other causes are not known, and nobody has checked in the game
  which of these texts it still shows.
- The catalog shows these texts too, after the named ones, and counts them in the progress (owner decision of
  2026-12-26, #1895).

**Texts per record, counting only what Companion names** (counted 2026-12-25 for #368, in the same files). One
quest names at most 112 texts and one deed 163. Three quests and one deed name more than 100, which is the most
one bulk approve takes. One text is in at most 29 quests, or 171 items.

**Texts per record with the other texts of its own file** (counted 2026-12-29 for #1895, `lotro-data` at
`cc65135` against our rows of Update 50.3). One quest has at most 243 texts. 82 quests and 3 deeds have more
than 100.

## Where `deeds.xml` holds texts (counted 2026-12-28, for #365)

Counted in `lore/deeds.xml` at the commit of the quest table above (`b843503d`): 36,776 tokens in 5,536 deeds,
none of them malformed. All of them are texts of deeds:

| Place in the record | Tokens |
|---|---|
| `@rawName` / `@description` | 5,536 / 5,287 |
| `objectives/objective/@text` | 4,042 |
| `objectives/objective/@loreOverride` / `@billboardOverride` / `@progressOverride` | 37 / 8 / 30 |
| `loreInfo` on elements inside an objective | 10,412 |
| `progressOverride` on elements inside an objective | 11,424 |

- **`loreInfo` and `loreOverride` are the same kind of text:** the story text of a step, such as one page of a
  book. `loreOverride` stands on the objective itself (`Quest_ObjectiveLoreOverride` in
  `DatObjectivesLoader.java`).
- On an element that has both, `loreInfo` always stands before `progressOverride`.
- No lore text and no progress text stands outside an objective today.
- Four texts are not in the text file of their own deed, unlike quests: one each in deeds 1879114136,
  1879114137, 1879114138 and 1879239085.

## Where `items.xml` holds texts, and where the name of an item is (counted 2027-01-02, for #374)

Counted in `items.xml` of `lotro-items-db` at `e444a5c1` (Update 50.3), against our own export of Update 50.4. The file
has 152,208 records, 65,896 of them with texts, and 108,075 tokens, none of them malformed:

| Place in the record | Tokens |
|---|---|
| `@description` | 62,574 |
| `@pluralName` | 42,194 |
| `stats/stat/@descriptionOverride` | 3,271 |
| `stats/specialEffect/@label` | 36 |

- **331 values in two of these places are plain words, not tokens:** 312 `descriptionOverride="-"` and 19 descriptions
  such as "It Toggles". 475 more `pluralName` values are blank.
- **All texts of one item are in one text file**, also the ones on inner elements. 3,317 named items have no
  description. No text file of an item is a file of a quest or a deed.
- An item names at most 12 texts. One description stands in up to 171 items.
- **`class` is the category a player knows** ("Armour: Head", "Quest Item"). Its list is `ItemClass`, in `lotro-data`. 263
  classes are in use, and only class 0 has no English name (`Undef`, 27 named items). The attribute `category` is an
  internal type: 88% of the items with texts are `ITEM`.

**The name of an item has no token, but it has a key.** The game keeps it in the item's own text file under the GossipId
228870261, the same number as in the `rawName` of most quests. Of the 65,886 items with a name and texts:

| | Items |
|---|---|
| The file has that text, and all items of the file have one name | 65,565 |
| The items of the file have different names (10 files) | 311 |
| The file has no such text (5 files) | 10 |

- In 65,560 of the 65,565 the text is Companion's name with at most a mark such as `[e]` behind it. Four "Yules Past"
  boxes got "2019-2024" in Update 50.4, and one "Westernesse-make Longbow" is a "Staff" in the game's text.
- One name text belongs to at most 41 items.
- 3,584 more texts stand in the files of 2,695 items, and Companion names none of them. 2,779 of them have letters.

## Data acquisition for the TMS

- **Primary: the `lotro-data` GitHub repo** — raw fetch
  `https://raw.githubusercontent.com/LotroCompanion/lotro-data/master/lore/quests.xml` (+
  `deeds.xml`, `enums/…`, `labels/en/enum-*.xml`), updated within days of each game update.
  The items come from `lotro-items-db` (`items.xml`), and the names of their classes from `lotro-data`.
- Alternative: the packaged app data (`app/data/lore/`) or the SourceForge package chain
  (`software.xml` descriptor) — both lag the repo slightly. Version metadata:
  `data/config/params.txt` (`current.version.name=24.9 Update 48.5`).

## Caveats for the join implementation

1. **Coverage is a subset** — join direction that always works: their `key:T:K` → our row. Many
   of our rows will belong to no catalog entry, such as UI strings and system messages. The quest and deed
   texts that Companion does not name belong to one through the entry's own file (#1895).
2. **Join on keys, never on text.** Their label *values* render arguments as named variables
   (`${PLAYER}`, `${NUMBER}`) where our export uses positional `<--DO_NOT_TOUCH!-->` markers.
   Text equality holds only for argless strings. We need their label values only for the names of the
   categories — our English source comes from our own export.
3. **Token width:** their `getTokenId()` is a Java `int` (max observed 266,424,533); our
   `GossipId` is stored as `long`. If an id > 2^31 ever appears, verify their decimal rendering —
   non-issue today.
4. **Names:** prefer `rawName` (`key:T:K`) as the name slot; the plain-DID label key is their
   convenience alias. An item has no `rawName`, but its name has a key of ours to find (the items above). Don't confuse deeds' legacy `key="Lore_of_the_Blade"` slug with i18n keys.
5. **Version skew is normal** in both directions (their 48.5/48.8 vs our 48.7): tokens referencing
   rows we don't have yet (or that we soft-removed) must be tolerated as dangling, not errors.
6. **No LICENSE anywhere** — attribution/contact is a courtesy decision, not a legal gate we can
   resolve from the repos.

## Strategic side-note (post-MVP)

Companion merges **community translation drops** (Russian v335, Spanish beta) as
`labels/<locale>/` files keyed by the same DAT tokens. Since our DB is keyed identically, a future
`labels/pl/` export from the TMS would give the Polish community a translated LOTRO Companion app
essentially for free — the reverse of the import this research enables.

## Local artifacts

- Shallow clones: `C:\Users\halin\RiderProjects\LotroCompanionOrg\{lotro-core,lotro-tools,lotro-data,lotro-data-extractor,lotro-companion,delta-common-l10n}`
- App with full 48.5 dataset: `C:\Users\halin\Downloads\lotro-companion-24.9.0.48.5\LotRO Companion\app\data\lore\`
- Legacy (EoA Book 11) dataset, same toolchain: `C:\Users\halin\Downloads\lotro-lore-database-SoABook11-4.0.1\`
