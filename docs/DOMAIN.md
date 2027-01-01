# Dokumentacja domeny — LotroKoniecDev TMS

> Przegląd modelu domenowego **Translation Management System** (TMS). **Kod jest źródłem prawdy**:
> gdy ten dokument mówi coś innego niż kod, popraw dokument. Reguły biznesowe ustala wiki
> (`CLAUDE.md` → „Source of truth").
>
> Zakres: tylko kontekst **TMS** (`src/TranslationSystem/**`). Patcher (`src/Patcher/**`) ma własny,
> prostszy model i nie jest tu opisany.

## Spis treści

1. [Przegląd architektury](#przegląd-architektury)
2. [Agregaty](#agregaty)
   - [1. Translation (rdzeń)](#1-translation--rdzeń-domeny)
   - [2. GameVersion](#2-gameversion)
   - [3. Translator](#3-translator-adr-0004)
   - [4. TranslationProposal (encja w agregacie Translation)](#4-translationproposal--encja-w-agregacie-translation-spec-0014-adr-0078)
   - [5. CatalogEntry](#5-catalogentry--wpis-katalogu-ze-swoimi-tekstami-spec-0008-adr-0086)
   - [6. CompanionDataset](#6-companiondataset--zapis-jednego-importu-spec-0008-adr-0086)
   - [7. GlossaryEntry](#7-glossaryentry--uzgodniony-termin-ze-swoją-historią-spec-0024-adr-0090)
3. [Maszyna stanów Translation — cykl aktualizacji](#maszyna-stanów-translation--cykl-aktualizacji-spec-0001)
4. [Obiekty wartości (Value Objects)](#obiekty-wartości-value-objects)
5. [Serwisy domenowe](#serwisy-domenowe)
6. [Projekcja: PrecomputedTranslationFile](#projekcja-precomputedtranslationfile)
7. [Repozytoria i Unit of Work](#repozytoria-i-unit-of-work)
8. [CQRS — rozdział read/write](#cqrs--rozdział-readwrite-adr-0002)
9. [Obsługa błędów](#obsługa-błędów)
10. [Struktura projektu](#struktura-projektu)
11. [Wzorce projektowe](#wzorce-projektowe)

---

## Przegląd architektury

TMS to jeden z **dwóch bounded contextów** w repo. Drugi to patcher CLI. Konteksty nie mają
wzajemnych referencji projektowych. Łączy je tylko kontrakt pliku `||` (format tłumaczeń). W całym
repo **nie ma mediatora (ADR-0001)**.

Kluczowe cechy:

- **Vertical Slice Architecture.** Jeden use case to jeden plik w `…API/Features/<Obszar>/<Akcja>.cs`
  (rekord komendy lub zapytania, handler, walidator). Handlery implementują własne
  `ICommandHandler<,>`/`IQueryHandler<,>` z `SharedKernel.Messaging`. Konsument wstrzykuje
  **zamknięty** interfejs handlera, zarejestrowany jawnie w DI (ADR-0001).
- **CQRS od pierwszego dnia (ADR-0002).** Komendy ładują i zmieniają agregaty przez repozytoria
  i `IUnitOfWork`. Zapytania czytają płaskie read modele przez `IApplicationReadDbContext`. Model
  zapisu nie obsługuje list ani wyszukiwania.
- **Błędy są wartościami.** Reguła biznesowa zwraca `Result.Failure(Error)` z fabryk
  `DomainErrors.*`. Guardy (`Ensure`, `ArgumentNullException`) są tylko na błędy programisty.
- **Brak prymitywnej obsesji.** Koncept z ograniczeniem lub tożsamością to `ValueObject` albo
  strongly-typed ID, nigdy surowy `string`/`int`/`Guid`.
- **Domain eventów jeszcze nie ma.** Własny, mały mechanizm zbuduje #1917 (decyzja właściciela z 2026-12-28).

Kierunek zależności (warstwy TMS):

```
API  ─▶  Domain  ─▶  Primitives        (Persistence / ReadModels(+EF) / Projections / Contracts wpinają się obok)
        (ReadModels ─▶ Primitives — read modele nie znają Domain; ADR-0007 „read projections are not aggregates")
```

Sześć agregatów (`Translation` z encją `TranslationProposal` w środku, `GameVersion`, `Translator`,
`CatalogEntry` ze swoimi tekstami `CatalogTextSlot`, `CompanionDataset` i `GlossaryEntry` z historią w
encjach `GlossaryChange`) i jedna **projekcja**
(`PrecomputedTranslationFile`): gotowy do pobrania plik `polish.txt`, który nie jest agregatem
(ADR-0007).

---

## Agregaty

### 1. Translation — rdzeń domeny

`src/TranslationSystem/…Domain/Aggregates/TranslationAggregate/Entities/Translation.cs`

Jeden **zmienny wiersz na fragment tekstu**, nigdy kopia na każdą wersję gry. Niesie angielskie
źródło, opcjonalny polski przekład i wskaźniki wersji. Dzięki nim widać, co zmieniło się w której
wersji, bez kopiowania wierszy przy każdym patchu (spec 0001).

| Właściwość | Typ | Rola |
|---|---|---|
| `FragmentKey` | `FragmentKey` (VO) | stała tożsamość `(FileId, GossipId)` we wszystkich wersjach gry; niezmienna |
| `Source` | `TranslationSource` (VO) | angielskie źródło: tekst i dwie kolumny argumentów jako jedna wartość |
| `TranslatedText` | `string?` | tekst w grze, a na wierszu bez tekstu w grze tekst oczekujący (`null`, dopóki nie ma żadnego; spec 0014) |
| `PreviousSourceText` | `string?` | zamrożone angielskie źródło, do porównania po unieważnieniu |
| `SubmittedById` | `TranslatorId?` | autor tekstu z `TranslatedText` (FK do `Translators`, **nie** `IdentityId` — ADR-0004) |
| `ApprovedById` | `TranslatorId?` | kto zatwierdził tekst w grze (FK do `Translators`) |
| `WaitingProposalId` / `WaitingProposal` | `TranslationProposalId?` / `TranslationProposal?` | oczekująca propozycja (najwyżej jedna; ADR-0078) |
| `LiveProposalId` / `LiveProposal` | `TranslationProposalId?` / `TranslationProposal?` | propozycja, której tekst jest w grze (ADR-0078) |
| `RejectedProposalId` | `TranslationProposalId?` | ostatni odesłany tekst, dopóki nie ma nowszego; samo id, bo żadna reguła wiersza nie czyta tego tekstu (#1345, ADR-0078) |
| `Status` | `TranslationStatus` | `Untranslated · Draft · Approved · NeedsReview · NothingToTranslate` |
| `IntroducedInVersion` | `GameVersionId` | wersja, w której fragment się pojawił |
| `LastSourceChangeInVersion` | `GameVersionId?` | wersja ostatniej zmiany źródła |
| `RemovedInVersion` | `GameVersionId?` | wersja miękkiego usunięcia (`null` = aktywny) |
| `CreatedAt` / `UpdatedAt` | `DateTimeOffset` | znaczniki czasu |
| `IsRemoved` | `bool` (wyliczane) | `RemovedInVersion is not null` |
| `ShownText` | `string?` (wyliczane) | tekst, który pokazuje formularz: oczekujący, a bez niego `TranslatedText` (spec 0019) |

Każde wczytanie daje wiersz z obiema propozycjami, także w imporcie: EF dołącza je do każdego
zapytania o wiersz (`AutoInclude`, ADR-0078 §3, ADR-0079), więc żadne wczytanie nie zwraca połowy
agregatu.

**Zachowania** (każde stempluje `UpdatedAt`):

- `Create(...)` — fabryka wiersza *dodanego* (pierwszy import lub diff): samo angielskie źródło,
  status `Untranslated` albo `NothingToTranslate` (patrz niżej), stempel `IntroducedInVersion`.
- `ApplySourceChange(newSource, changedInVersion, now)` — źródło się zmieniło. Nadpisuje angielskie
  źródło. Jeśli wiersz był `Draft` lub `Approved`, **unieważnia** polski (→ `NeedsReview`) i zamraża
  stary angielski w `PreviousSourceText`. Wiersz bez polskiego (`Untranslated` albo
  `NothingToTranslate`) dostaje status od nowa, według nowego angielskiego. Czyści miękkie usunięcie.
  Stempluje `LastSourceChangeInVersion`.
- `ApplyNothingToTranslateRule(now)` — dla wiersza sprzed #1421, z kroku uruchamianego ręcznie (#1822).
  Tylko `Untranslated` → `NothingToTranslate`, gdy angielski pasuje do reguły, także na wierszu miękko
  usuniętym, ale nigdy na wierszu z odesłanym tekstem (#1345). Zwraca, czy wiersz się zmienił; gdy nie, `UpdatedAt` zostaje.
- `MarkRemoved(removedInVersion, now)` — miękkie usunięcie: wiersz wypada z pracy i z pobieranego
  pliku, ale nigdy nie jest kasowany.
- `Restore(now)` — para wraca z identycznym źródłem: czyści usunięcie, poprzedni status (także
  `Approved`) zostaje, bo stary polski nadal pasuje.
- `Shows(typedText)` — czy wiersz już pokazuje ten tekst, w postaci, w jakiej zapisałby go zapis. Handler
  zapisu wtedy nic nie zapisuje (#1589).
- `Propose(typedText, author, origin, copiedFromProposalId, now)` — każdy zapis nowego tekstu to nowa
  oczekująca propozycja (`TranslationProposal`, encja w agregacie wiersza, ADR-0078); poprzednia oczekująca
  dostaje „zastąpiona”. Wiersz z tekstem w grze zostaje `Approved` i plik się nie zmienia,
  `NeedsReview` zostaje `NeedsReview`, wiersz bez tekstu w grze dostaje `Draft`. Tekst dłuższy, niż
  zmieści DAT, albo z inną liczbą znaczników `<--DO_NOT_TOUCH!-->` niż obecny angielski rzuca
  wyjątek, bo to błąd programisty; komunikat dla tłumacza daje `SaveTranslatedText`: jego walidator
  (ADR-0043) i wywołanie `Source.CheckPlaceholderCountOf` (#1437). Zapisuje tekst bez końcowych
  znaków nowej linii, które usuwa `Source.RemoveTrailingLineBreaksFrom` (#1476). Znaki, których gra
  nie używa, wołający usuwa wcześniej (`UnsupportedCharacters`, niżej). Wiersz usunięty
  odmawia (`CheckCanPropose`).
- `Approve(proposalId, seenUpdatedAt, approvedBy, now, olderProposal)` — zatwierdza propozycję o id, które widział
  recenzent, przy `UpdatedAt` z jego strony; zatwierdzić można oczekującą, tę w grze (wiersz „Do
  ponownego sprawdzenia”) albo starszą zatwierdzoną wersję wiersza (przywrócenie, #50),
  inaczej 409, poza powtórką własnego zatwierdzenia (spec 0014). Wymaga polskiej treści i
  nieusuniętego wiersza. Tekst z inną liczbą znaczników `<--DO_NOT_TOUCH!-->` niż obecny angielski
  odrzuca tym samym błędem co zapis (#1524). Ustawia `Approved`, stempluje recenzenta, czyści
  `PreviousSourceText`, przesuwa `LiveProposalId` (kopię z ponownego zatwierdzenia i z przywrócenia EF wstawia przez
  `LiveProposal`), zwraca `Result`. Starszą wersję handler czyta osobno i podaje w `olderProposal`, bo
  wczytany wiersz jej nie ma; jej liczba znaczników musi pasować do obecnego angielskiego (#1524).
- `Reject(proposalId, reason, rejectedBy, now, decidedProposal)` — odsyła oczekującą propozycję do poprawy
  z powodem (#1345). Tekst w grze i status zostają. Wiersz bez tekstu w grze traci ostatni polski i dostaje
  `Untranslated`, także gdy w angielskim nie ma nic do przetłumaczenia. Nikt nie odsyła swojego tekstu.
  Powtórka własnego odesłania nic nie zmienia i zostawia pierwszy powód; do niej handler czyta wskazaną
  propozycję osobno i podaje w `decidedProposal`. Każda inna propozycja → 409.

### 2. GameVersion

`src/TranslationSystem/…Domain/Aggregates/GameVersionAggregate/Entities/GameVersion.cs`

Wersja gry rejestrowana ręcznie przez admina (watcher forum M2-18/#85 przesunięty po MVP, ADR-0030).
Tożsamością jest `GameVersionId`. `LotroNotationVersion` (VO w postaci kanonicznej) to unikalny numer,
który ustala porządek wersji i który admin może poprawić (ADR-0089). Status:
`Unprocessed → Processed`, z boczną ścieżką `Superseded`.

| Właściwość | Typ | Rola |
|---|---|---|
| `LotroNotationVersion` | `LotroNotationVersion` (VO) | kanoniczna notacja kropkowa, np. `48.0` |
| `DetectedAt` | `DateTimeOffset` | kiedy admin wpisał wersję; **nie** ustala porządku wersji (ADR-0089) |
| `Status` | `GameVersionStatus` | `Unprocessed · Processed · Superseded` |

**Zachowania** (zwracają `Result` i bronią przejść stanu):

- `MarkAsProcessed()` — `Superseded` nie może zostać przetworzony. Każdy inny status → `Processed`.
  Ponowny import do wersji już przetworzonej jest dozwolony i nic nie zmienia.
- `MarkSuperseded()` — `Processed` nie może przejść w `Superseded` (zrobionej pracy nie cofamy).
  Nieprzetworzone wersje z niższym numerem są oznaczane hurtem, gdy wersja z wyższym zostaje
  przetworzona.
- `EnsureCanBeDeleted()` — usunąć nie można tylko wersji `Processed`, bo tylko do niej był import
  i wskazują na nią tłumaczenia. `Unprocessed` i `Superseded` można usunąć, co zwalnia ich numer
  (#624). Warunek „żadne tłumaczenie nie wskazuje na wersję" sprawdza handler `DeleteGameVersion`.
- `Renumber(version, registeredVersions)` — poprawia błędny numer w każdym statusie i nic poza nim. Nowy
  numer musi być wolny, wyższy od wersji zarejestrowanych wcześniej i niższy od zarejestrowanych później.
- `Create(version, detectedAt, registeredVersions)` — fabryka; nowa wersja jest `Unprocessed`, a jej numer
  musi być wyższy od każdego zarejestrowanego. Obie metody dostają cały rejestr tylko do porównania.

### 3. Translator (ADR-0004)

`src/TranslationSystem/…Domain/Aggregates/TranslatorAggregate/Entities/Translator.cs`

Lokalny dla TMS, chudy profil zalogowanego użytkownika, który edytuje tłumaczenia. Trzyma nazwę
pokazywaną w edytorze (`DisplayName`, opcjonalny `Email`). Kluczem jest `IdentityId`, czyli id
użytkownika z AuthSystem. Profil powstaje **leniwie i idempotentnie** przy **pierwszym
uwierzytelnionym żądaniu** (`TranslatorProvisioningMiddleware`; ADR-0004, aneks 2026-06-24).
Handlery zapisu same też tworzą profil przed stemplowaniem FK. Wynik „tożsamość → `TranslatorId`"
jest w cache (`HybridCache`, TTL 5 min, z odciskiem claimów — PERF-07). Szczegóły:
[auth-tutorial.md](auth-tutorial.md) i ADR-0004.

| Właściwość | Typ | Rola |
|---|---|---|
| `IdentityId` | `IdentityId` (STID) | jedyna referencja do Auth między kontekstami; **unikalna** |
| `DisplayName` | `DisplayName` (VO) | nazwa w edytorze (z claimu `name`) |
| `Email` | `Email?` (VO) | opcjonalny (claimu `email` może nie być) |
| `ProvisionedAt` | `DateTimeOffset` | czas utworzenia profilu (niezmienny) |

**Zachowania:**

- `RefreshProfile(displayName, email)` — kopiuje `DisplayName`/`Email` z bieżących claimów;
  provisioner woła ją tylko, gdy claimy się zmieniły. Przemianowane konto nadąża samo, bez osobnej synchronizacji. Nie stempluje czasu.
- `Erase()` — po usunięciu konta w AuthSystem (ADR-0065) zdejmuje osobę z profilu: `DisplayName`
  staje się `Usunięte konto` (`Translator.ErasedDisplayName`), `Email` = `null`. Profil i jego
  tłumaczenia zostają. Wywołanie drugi raz nic nie zmienia.
- `Create(identityId, displayName, email, now)` — fabryka, stempluje niezmienny `ProvisionedAt`.

**Łańcuch referencji:** `Translation.SubmittedById/ApprovedById → Translator.Id (TranslatorId)`,
a `Translator.IdentityId → użytkownik Auth`. Jeden wiersz `Translator` zamiast kopii nazwy na każdym
`Translation`: po zmianie nazwy nic się nie rozjeżdża (ADR-0004).

### 4. TranslationProposal — encja w agregacie Translation (spec 0014, ADR-0078)

`src/TranslationSystem/…Domain/Aggregates/TranslationAggregate/Entities/TranslationProposal.cs`

Jeden zapisany tekst wiersza. Propozycje tylko przybywają: tekst się nie zmienia, a wynik ustawia się
raz (oczekująca, potem zatwierdzona, zastąpiona, odrzucona albo wycofana). To encja (`Entity`), nie
agregat: nie ma repozytorium, więc żaden kod nie usunie jej przez domenę. `Translation` trzyma
oczekującą i tę w grze (id i nawigację) i sam pilnuje reguł; repozytorium wczytuje je razem z
wierszem, a nową propozycję EF wstawia przez nawigację wiersza. Zapis i zatwierdzenie zmieniają jeden
agregat w jednej transakcji. Historii wszystkich propozycji `Translation` nie trzyma (ADR-0078 §2);
edytor czyta ją przez read model (`ListTranslationHistory`, #50).

| Właściwość | Typ | Rola |
|---|---|---|
| `TranslationId` | `TranslationId` | wiersz, do którego należy |
| `Text` | `TranslationProposalText` (VO) | tekst bez końcowych znaków nowej linii (#1476) i bez znaków, których gra nie używa (ADR-0043), do 32767 znaków |
| `AuthorId` | `TranslatorId` | autor tekstu |
| `CreatedAt` / `WrittenAt` | `DateTimeOffset` | kiedy powstała / kiedy napisano tekst (kopia zachowuje czas tekstu, który kopiuje) |
| `Origin` | `TranslationProposalOrigin` | `Save`, `PatternSave`, `AiDraft`, `IdenticalTextCopy`, `Backfill`, `OlderVersionPutBack`, `ApprovedAgain` |
| `CopiedFromProposalId` | `TranslationProposalId?` | propozycja, którą kopiuje (kopia identycznego tekstu, zatwierdzenie ponownie, przywrócenie starszej wersji) |
| `Outcome` | `TranslationProposalOutcome` | `Waiting`, `Approved`, `Rejected`, `Replaced`, `Withdrawn` |
| `DecidedById` / `DecidedAt` | `TranslatorId?` / `DateTimeOffset?` | kto i kiedy zdecydował |
| `RejectionReason` | `TranslationRejectionReason?` (VO) | powód odesłania, do 1000 znaków; ustawiony dokładnie przy `Rejected` (#1345) |

Tego, że na wiersz czeka najwyżej jedna propozycja, pilnuje częściowy indeks unikalny w bazie (INV-1.13).

### 5. CatalogEntry — wpis katalogu ze swoimi tekstami (spec 0008, ADR-0086)

`src/TranslationSystem/…Domain/Aggregates/CatalogEntryAggregate/Entities/CatalogEntry.cs`

Jedna rzecz, którą gracz zna z nazwy: quest, deed, przedmiot. Pochodzi z plików LOTRO Companion. Import
podmienia wszystkie wpisy danego rodzaju, a pojedynczego nikt nie edytuje, więc po `Create` nic się w nim
nie zmienia.

| Właściwość | Typ | Rola |
|---|---|---|
| `Did` | `CatalogEntryDid` (VO) | id z gry; wskazuje wpis tylko razem z rodzajem |
| `Kind` | `CatalogKind` | rodzaj; baza trzyma jego nazwę jako tekst |
| `Name` / `Category` | `CatalogEntryName` / `CatalogEntryCategory?` (VO) | angielska nazwa i kategoria, w jednej linii |
| `Level` | `int?` | poziom z pliku źródłowego; `-1` (poziom postaci) i `-2` (poziom potyczki) to kody, nie poziomy |
| `TextSlots` | `IReadOnlyList<CatalogTextSlot>` | teksty, które wymienia LOTRO Companion, zawsze w kolejności `SortOrder`; pozostałe teksty z pliku questa albo deeda dokłada dopiero odczyt (INV-13.12) |

`Create(did, kind, name, category, level, texts)` dostaje teksty jako listę `CatalogText` i odmawia pustej.
Miejsce na liście jest kolejnością, więc kolejność nie może się powtórzyć, a tekst nie może trafić do
cudzego wpisu. `CatalogTextSlot` (rola, numer celu, `FragmentKey`) to encja w agregacie: tworzy ją tylko
wpis. `ICatalogEntryRepository` ma tylko to, czego potrzebuje import: dodanie wpisów, usunięcie całego rodzaju,
liczbę pasujących tekstów i odświeżenie statystyk, z których baza wybiera plan zapytania. Nie wczytuje
wpisu, bo dziś nic go nie zmienia (ADR-0086). Kraina i grupa kategorii nie są w agregacie: liczy je przy każdym
odczycie `CatalogCategoryPlaces` (niżej, w serwisach domenowych).

### 6. CompanionDataset — zapis jednego importu (spec 0008, ADR-0086)

`src/TranslationSystem/…Domain/Aggregates/CompanionDatasetAggregate/Entities/CompanionDataset.cs`

Kto (`ImportedById`), kiedy (`ImportedAt`), pod jaką etykietą (`Label`) i ile wgrał (`PerKind`, jeden
`CompanionKindCounts` na rodzaj). Wierszy tylko przybywa. Import ma co najmniej jeden rodzaj, rodzaj występuje
raz, ma co najmniej jeden wpis i co najmniej tyle tekstów co wpisów. Po `Create` listy nie da się zmienić.

### 7. GlossaryEntry — uzgodniony termin ze swoją historią (spec 0024, ADR-0090)

`src/TranslationSystem/…Domain/Aggregates/GlossaryEntryAggregate/Entities/GlossaryEntry.cs`

Jedno ustalone tłumaczenie jednego angielskiego terminu. Termin z dwoma znaczeniami to dwa wpisy, każdy z
własną notatką.

| Właściwość | Typ | Rola |
|---|---|---|
| `EnglishTerm` / `PolishTerm` | `GlossaryEnglishTerm` / `GlossaryPolishTerm` (VO) | termin, zapisany znakami gry (`GlossaryTermText.Flatten`), i jego uzgodniony polski |
| `Note` | `GlossaryNote?` (VO) | kiedy go używać |
| `OtherPolishForms` | `GlossaryOtherPolishForms` (VO) | inne poprawne formy, które ostrzeżenie też przyjmuje |
| `WarnsWhenMissing` | `bool` | czy zapis bez tego terminu zatrzymuje się na ostrzeżeniu |
| `MatchText` | `string` | co musi być w angielskim tekście (`GlossaryTermText.LiteralOf`); zapisana kopia tej reguły |
| `IsRemoved` | `bool` | wpis usunięty zostaje w tabeli dla historii |
| `Version` | `int` | rośnie o 1 przy każdej zmianie; formularz odsyła wersję, którą widział |
| `NewChanges` | `IReadOnlyList<GlossaryChange>` | tylko zmiany zrobione na tym obiekcie, do zapisu; po wczytaniu pusta, więc to nie historia (ADR-0079) |

`Create`, `Change` i `Remove` same dodają wpis historii (`GlossaryChange`: kto, kiedy, tekst przed i po),
więc żaden handler nie może o nim zapomnieć. `Change` odmawia (409), gdy ktoś zmienił termin po otwarciu
formularza, a ten sam tekst jeszcze raz to sukces bez zapisu. Historii nie wczytuje żadne załadowanie, bo
żadna reguła jej nie czyta. Każdy wpis historii wskazuje swój termin kluczem obcym (`EntryId`), a termin nie
wskazuje historii.

---

## Maszyna stanów Translation — cykl aktualizacji (spec 0001)

**Jeden enum `TranslationStatus`**, bez osobnej flagi unieważnienia. Dzięki temu nie da się zapisać
nielegalnej kombinacji, np. „Approved i jednocześnie unieważniony". Unieważnienie *jest* przejściem do
`NeedsReview`.

```
                    Create (import: dodany wiersz, w którym jest co tłumaczyć)
                              │
                              ▼
                      ┌──────────────┐
                      │ Untranslated │
                      └──────┬───────┘
                 Propose (zapis)
                              ▼
                            Draft ──────── Approve ────────▶ Approved ── Propose: zostaje Approved,
                                                               ▲   │      poprawka czeka (#1384)
                                                       Approve │   │ ApplySourceChange (import:
                                                               │   │ zmiana źródła nad pracą polską)
                                                               │   ▼
            Propose: zostaje NeedsReview (#1384) ─────── NeedsReview
                               ▲   (unieważnienie: zamrożenie PreviousSourceText)
                               └── ApplySourceChange (kolejne zmiany źródła nadpisują
                                    Source, ale PreviousSourceText zostaje zamrożony)
```

- **Nie do tłumaczenia** (`NothingToTranslate`, #1421; wiki `Mechanizm-diff`) = wiersz bez polskiego,
  w którego angielskim nie ma nic do przetłumaczenia. Rozstrzyga `NothingToTranslateRule`: po usunięciu
  placeholderów, znaczników gramatycznych (`[ps]`) i wpisanych znaków `\n` nie zostaje żadna litera,
  albo angielski jest notatką twórców gry (zaczyna się od słowa `DNT`, jest dokładnie `TBD` albo dokładnie
  `This is your objective description.`). Status nadaje `Create`, a `ApplySourceChange` sprawdza go od
  nowa w obie strony (`Untranslated` ↔ `NothingToTranslate`). Wiersz z polskim nigdy go nie dostaje.
  Import nie sprawdza wiersza, którego angielski się nie zmienił, więc wierszom sprzed #1421 status nadaje
  `ApplyNothingToTranslateRule` z kroku, który uruchamia człowiek (#1822, runbook).
  Taki wiersz nie przyjmuje zapisu (`CheckCanPropose`), nie ma go na liście bez filtra statusu, w
  licznikach postępu, w panelu identycznych wierszy ani w kopii do nich.
- **Unieważnienie** = `Draft`/`Approved` → `NeedsReview` w `ApplySourceChange`. `PreviousSourceText`
  trzyma angielski, pod który napisano *obecny* polski. Kolejne zmiany źródła go nie nadpisują. Od
  #1384 zapis zostawia `NeedsReview`, więc po nowym tłumaczeniu i kolejnej zmianie angielskiego jest
  to angielski pierwszego unieważnienia (decyzja właściciela z 29.11.2026, spec 0014).
- **Approve** = `Draft`/`NeedsReview` → `Approved`. Czyści `PreviousSourceText` i wraca wiersz do
  pobieranego pliku.
- **Zapis** (`Propose`, od #1384) na `NeedsReview` zostawia `NeedsReview`, a `PreviousSourceText`
  zostaje do akceptacji (spec 0014).
- **„Fallback do angielskiego":** angielski tekst nigdy nie trafia do pola polskiego. Unieważniony
  wiersz wypada z pobieranego pliku, więc `patch` nie nałoży nieaktualnego polskiego (spec 0001).

`GameVersionStatus` działa tak samo: jeden enum `Unprocessed · Processed · Superseded` zamiast boola
i flagi.

---

## Obiekty wartości (Value Objects)

Wszystkie dziedziczą po `SharedKernel.BuildingBlocks.ValueObject` (równość po `GetAtomicValues()`),
walidują w `Create(...)` przez `Result` i są niezmienne.

| VO | Plik | Reguła |
|---|---|---|
| `FragmentKey` | `…TranslationAggregate/ValueObjects/FragmentKey.cs` | `FileId > 0` i `GossipId >= 0`; tożsamość `(FileId, GossipId)`: `FileId` wskazuje subplik DAT, `GossipId` (8 bajtów) fragment w nim |
| `TranslationSource` | `…TranslationAggregate/ValueObjects/TranslationSource.cs` | `Text` + `ArgsOrder` + `ArgsId` jako **jedna** wartość (inny układ placeholderów = inne znaczenie); pusta kolumna argumentów i `NULL` dają `null`; tekst jest surowy, bez escape'u z pliku (ADR-0039); `RemoveTrailingLineBreaksFrom` — reguła końcowych nowych linii polskiego (niżej); `CheckPlaceholderCountOf` / `CountPlaceholders` — polski musi mieć tyle znaczników co ten angielski (niżej) |
| `LotroNotationVersion` | `…GameVersionAggregate/ValueObjects/LotroNotationVersion.cs` | gramatyka `digits(.digits)*`, od jednego do trzech członów (aneks ADR-0003 z 2026-08-28), max 11 znaków; **forma kanoniczna**: końcowe zera są obcinane, więc `48` = `48.0` = `48.0.0` (ADR-0003) |
| `DisplayName` | `…TranslatorAggregate/ValueObjects/DisplayName.cs` | niepuste, ≤ **150** znaków (po trim) |
| `Email` | `…TranslatorAggregate/ValueObjects/Email.cs` | niepuste, ≤ **250**, regex `^[^@\s]+@[^@\s]+\.[^@\s]+$`; opcjonalny na `Translator` |
| `CatalogEntryDid` | `…CatalogEntryAggregate/ValueObjects/CatalogEntryDid.cs` | id z gry (DID) od **1879048192** do **2147483647**; wskazuje wpis katalogu tylko razem z rodzajem (ADR-0086) |
| `CatalogEntryName` | `…CatalogEntryAggregate/ValueObjects/CatalogEntryName.cs` | niepuste, w jednej linii, ≤ **256** znaków |
| `CatalogEntryCategory` | `…CatalogEntryAggregate/ValueObjects/CatalogEntryCategory.cs` | niepuste, w jednej linii, ≤ **100** znaków; opcjonalna na `CatalogEntry` |
| `CatalogTextRole` | `…CatalogEntryAggregate/ValueObjects/CatalogTextRole.cs` | do czego jest tekst; niepuste, ≤ **50** znaków (po trim) |
| `CompanionDatasetLabel` | `…CompanionDatasetAggregate/ValueObjects/CompanionDatasetLabel.cs` | niepuste, ≤ **100** znaków (po trim) |
| `CompanionKindCounts` | `…CompanionDatasetAggregate/ValueObjects/CompanionKindCounts.cs` | liczby importu dla jednego rodzaju; brakujące teksty liczy sam; nazwy właściwości są kluczami JSON w bazie |
| `GlossaryEnglishTerm` / `GlossaryPolishTerm` | `…GlossaryEntryAggregate/ValueObjects/` | w jednej linii, max 100 znaków, co najmniej jedna litera lub cyfra (angielski: bez zewnętrznych `…`) |
| `GlossaryNote` | `…GlossaryEntryAggregate/ValueObjects/GlossaryNote.cs` | w jednej linii, max 500 znaków; pusta notatka to `null` na wpisie |
| `GlossaryOtherPolishForms` | `…GlossaryEntryAggregate/ValueObjects/GlossaryOtherPolishForms.cs` | do 20 form, każda max 100 znaków i z literą lub cyfrą, bez powtórek; zapisane jako jeden tekst, forma na linię |
| `GlossaryEntryText` | `…GlossaryEntryAggregate/ValueObjects/GlossaryEntryText.cs` | wszystko, co człowiek wpisuje w terminie; historia trzyma to przed zmianą i po niej |

Teksty katalogu (nazwa, kategoria, rola, etykieta) są najpierw czyszczone ze znaków, których gra nie używa, a dopiero
potem sprawdzane.

**Końcowe nowe linie polskiego (#1476, ADR-0039, poprawka z 2026-11-21).**
`TranslationSource.RemoveTrailingLineBreaksFrom(translatedText)` to reguła dla każdej ścieżki, która
zapisuje polski. Leży na angielskim VO, bo to angielski decyduje, czy nowa linia zostaje. Tłumacz,
który na końcu tekstu wciśnie Enter, wysyła CR LF, a teksty gry nigdy nie kończą się prawdziwą nową
linią. Gdy angielski nie kończy się CR ani LF, metoda usuwa cały ciąg CR i LF z końca polskiego.
Spacje, tabulatory, wpisane dwa znaki `\n` i nowe linie w środku tekstu zostają. Dziś woła ją tylko
`Propose` (na własnym `Source`); każda nowa ścieżka zapisu polskiego woła ją na
`Translation.Source`, bo propozycje nie trzymają angielskiego. Tekst z samych nowych linii
wraca pusty, więc wołający najpierw odrzuca pusty tekst.

**Znaki, których gra nie używa (aneks ADR-0043 z 2026-12-13).**
`UnsupportedCharacters.RemoveFrom(text)` (w `TranslationSystem.Primitives`) usuwa z polskiego znaki
sterujące poza tabulatorem, CR i LF oraz U+2028 i U+2029. Znak, który łamie linię (U+000B, U+000C,
U+0085, U+2028, U+2029), zamienia na spację, a U+001E (łącznik wklejony z Worda) na łącznik, żeby
słowa się nie skleiły. Handler zapisu woła ją przed
każdym sprawdzeniem, bo bez tych znaków tekst może być pusty albo mieć o jeden znacznik więcej; każda
nowa ścieżka zapisu polskiego robi to samo. `TranslationProposalText.Create` odmawia tekstu, w którym
taki znak został: to guard programisty. Patcher ma własną kopię reguły i pomija taki wiersz.

**Liczba znaczników polskiego (#1437, aneks ADR-0043 z 2026-11-22).**
`TranslationSource.CheckPlaceholderCountOf(translatedText)` zwraca błąd walidacji
`TranslationEntity.TranslatedText.PlaceholderCountMismatch`, gdy polski ma inną liczbę znaczników
`<--DO_NOT_TOUCH!-->` niż ten angielski. Patcher tnie tekst na znaczniku, a gra wstawia argument
w każde cięcie, więc inna liczba nie zadziała w grze. Liczy się obecny angielski, nigdy
`PreviousSourceText`. Dziś wołają ją `SaveTranslatedText` i `FillIdenticalTranslations` przed limitem
zapisów (`TranslationSaveBudgetGate.CheckWritable`), a `Propose` pilnuje tego samego jako guard
programisty. Każda nowa ścieżka, w której człowiek albo plik wysyła polski,
woła ją na `Translation.Source`, zanim cokolwiek zapisze. `Approve` sprawdza
nią tekst wskazanej propozycji, zanim cokolwiek zmieni, i zwraca błąd, a nie rzuca: po imporcie wiersz
może słusznie mieć polski z inną liczbą (#1524).

Strongly-typed ID (`TranslationId`, `TranslationProposalId`, `GameVersionId`, `TranslatorId`,
`PrecomputedTranslationFileId`, `CatalogEntryId`, `CatalogTextSlotId`, `CompanionDatasetId`,
`GlossaryEntryId`, `GlossaryChangeId`) leżą w `TranslationSystem.Primitives`; `IdentityId` (wspólny z Auth) leży w
`SharedKernel/StronglyTypedIds`. To ręcznie pisane `readonly record struct` z interfejsem
`IStronglyTypedId<T>`, bez pakietu ani generatora (ADR-0010). Nowe ID to **GUID v7**
(`Guid.CreateVersion7()`, uporządkowane w czasie). W JSON są **gołym stringiem GUID**
(`StronglyTypedIdJsonConverter<T>`).

---

## Serwisy domenowe

### TranslationDiffService

`src/TranslationSystem/…Domain/Aggregates/TranslationAggregate/Services/TranslationDiffService.cs`

Czysty diff (`static class`, `ComputePlanAsync`) wgranego `exported.txt` z zapisanym stanem źródeł,
po tożsamości fragmentu w całym pliku. Pracuje na wierszach wartości (spec 0006): upload przychodzi
jako mapa klucz → hash (`FragmentKeyValue` → `SourceHash`), katalog płynie jako strumień
`StoredSourceDigest`, a źródła porównuje się hash do hasha. Serwis nie trzyma więc ani tekstów
źródeł, ani agregatów. Zwraca `TranslationDiffPlan` **bez dotykania bazy**. Handler importu wykonuje
plan w swojej transakcji, gdy przejdzie guard truncacji. Pięć wyników:

| Wynik | Warunek | Akcja |
|---|---|---|
| **Added** | para nieznana | `Create` (samo źródło; status według angielskiego, #1421) |
| **Source-changed** | para znana, źródło różne | `ApplySourceChange` (unieważnia polski, jeśli był) |
| **Removed** | zapisana para nieobecna w uploadzie | `MarkRemoved` (miękko) |
| **Restored** | wcześniej usunięta para wraca z identycznym źródłem | `Restore` |
| **Unchanged** | para znana, źródło identyczne | nic |

**Echo (spec 0012).** Admin eksportuje z własnej, spatchowanej gry, więc wiersz z naszym polskim
wraca jako „źródło". Gdy przychodzący hash różni się od źródła, ale pasuje do
`StoredSourceDigest.EchoHash` (hash obecnego polskiego), wiersz liczy się jak niezmieniony (albo
przywrócony, jeśli był usunięty). `EchoedCount` służy tylko do raportu.

`TranslationDiffPlan` (`…/Services/TranslationDiffPlan.cs`) liczy też `RemovedFraction`: jaką część
aktywnych wierszy upload by usunął. Przy pierwszym imporcie nie ma aktywnych wierszy, więc wynosi 0
i guard truncacji nie zadziała. `HasPolish` (`Draft`/`Approved`/`NeedsReview`) decyduje, czy zmiana
źródła liczy się jako unieważnienie (`InvalidatedCount`).

### CatalogCategoryPlaces, CatalogLevels, CatalogStoryPlace

`src/TranslationSystem/…Domain/Aggregates/CatalogEntryAggregate/Services/`

Trzy czyste funkcje strony startowej katalogu (spec 0008, #1974). Nic z nich nie trafia do bazy.

- **`CatalogCategoryPlaces.Of(nazwy)`** daje każdej nazwie kategorii jej grupę, krainę i część krainy. Dostaje nazwy
  questów i deedów razem, bo miejsce jednej nazwy może zależeć od innych. Nazwy wpisane ręcznie są w
  `CatalogCategoryLines`. `Fold` to postać, w której porównuje się nazwy: bez akcentów, małymi literami, bez „The” na
  początku.
- **`CatalogLevels.Of(poziomy)`** daje zakres poziomów od 10. do 90. percentyla i medianę, z której wychodzi przedział
  krainy. Poziom poniżej 1 to kod gry i się nie liczy.
- **`CatalogStoryPlace.Of(nazwa)`** czyta tom i księgę z nazwy „Epic - Vol. I, Book 9: …”, żeby księga 9 stała przed
  księgą 10.

---

## Projekcja: PrecomputedTranslationFile

`src/TranslationSystem/LotroKoniecDev.TranslationSystem.Projections/PrecomputedTranslationFile.cs`

Gotowy do pobrania plik `polish.txt`: wiersze `Approved` i nieusunięte, posortowane po `FileId`, potem
`GossipId`. Serwuje go `GET /api/v1/translation-files/{lang}` z ETagiem z treści (hex SHA-256).
ETag jest też hashem integralności dla patchera (AUDIT-SEC-01). Plik jest przebudowywany po każdym
zapisie, który zmienia zbiór dystrybucji. Pełne pobranie strumieniuje kopię z dysku API, zapisaną raz
na każdy hash treści (ADR-0064). Hash aktualnego pliku API trzyma w pamięci i ustawia go przebudowa, więc pytanie
„czy plik się zmienił” nie budzi bazy (#1941).

**Nie jest agregatem (ADR-0007 „read projections are not aggregates").** To `Entity`, nie
`AggregateRoot`: nie broni żadnej reguły, jest wyliczany i można go odbudować. Dlatego:

- żyje w osobnym projekcie `TranslationSystem.Projections` (Domain go nie referuje). Typ jest
  niezmienny i służy tylko do wstawienia pierwszego wiersza dla języka;
- zapisuje go osobny port `IPrecomputedTranslationFileStore` (`TryRefreshAsync` — jeden `UPDATE`
  w miejscu, bez ładowania starej, wielomegabajtowej treści (PERF-04) — i `Insert`), **nie**
  `IRepository`. Repozytoria są tylko dla agregatów. Implementacja:
  `…Persistence/Projections/PrecomputedTranslationFileStore.cs`;
- przebudowuje go `IPrecomputedTranslationFileProjector` **w tle, z debounce** (PERF-04, ADR-0021).
  Handler, który zmienia plik (import, approve, bulk approve), po commicie tylko woła
  `ITranslationFileRebuildScheduler.Schedule(...)`. Zapis tłumaczenia pliku nie zmienia i przebudowy nigdy
  nie planuje (INV-8.5): prosi tylko o nowe liczenie liczb strony głównej (INV-8.13). Worker zbiera sygnały
  (okno domyślnie 2 s, `TranslationFileRebuild:DebounceWindow`) i robi jedną przebudowę naraz. Odpowiedź nie
  czeka, więc pobranie może chwilę „gonić" commit.

Strona odczytu (`PrecomputedTranslationFileReadModel`) i typ zapisu mapują się na **tę samą tabelę**
`TranslationArtifacts` (nazwa tabeli została po zmianie nazwy typu — ADR-0007).

---

## Repozytoria i Unit of Work

- `IRepository<TAggregateRoot, TId>` (`SharedKernel/BuildingBlocks/IRepository.cs`) jest **tylko dla
  agregatów** (`where TAggregateRoot : AggregateRoot<TId>`). Konkretnie: `ITranslationRepository`
  (wczytuje wiersz z obiema propozycjami, ADR-0078), `IGameVersionRepository`, `ITranslatorRepository`,
  `IGlossaryEntryRepository` (interfejsy w Domain, implementacje w
  `…Persistence/DomainRepositories/` nad `GenericRepository`). `ICatalogEntryRepository` i
  `ICompanionDatasetRepository` celowo go nie rozszerzają, bo ta baza daje wczytanie agregatu, a wczytanie wpisu z
  rodzajem, którego wydanie nie zna, kończy się błędem (ADR-0086).
- Metoda repozytorium nigdy nie wymienia `Include`: części agregatu wczytuje model kontekstu zapisu
  (obiekt wartości jako typ złożony, posiadany albo właściwość z konwerterem, encja podrzędna przez
  `AutoInclude`), a inny
  agregat wskazuje się tylko jego id, bez nawigacji (ADR-0079).
- `IUnitOfWork` (`…Persistence/DbContexts/Abstractions/IUnitOfWork.cs`) to punkt commitu.
  Implementuje go `ApplicationWriteDbContext`.
- `IPrecomputedTranslationFileStore` to osobny **Store** (nie repozytorium) dla projekcji
  (interfejs w `…Projections/IPrecomputedTranslationFileStore.cs`, implementacja w
  `…Persistence/Projections/PrecomputedTranslationFileStore.cs`). `Store` obok `Repository` to
  decyzja z ADR-0007, nie niespójność.

---

## CQRS — rozdział read/write (ADR-0002)

| | Zapis | Odczyt |
|---|---|---|
| Kontekst | `ApplicationWriteDbContext` (= `IUnitOfWork`, ma migracje) | `ApplicationReadDbContext` za `IApplicationReadDbContext` |
| Model | agregaty domenowe (zmienne) | płaskie read modele (`IReadOnlyEntity<TId>`; modele katalogu go nie implementują, bo nie mają `CreatedAt`) |
| Kto | command handlery (repozytoria + UoW) | query handlery (LINQ po read modelach) |

Read modele (`TranslationSystem.ReadModels`) i ich konfiguracje EF (`…ReadModels.EntityFramework`)
mapują się na **te same tabele** co model zapisu (`ToTable("Translations")` po obu stronach). To inny
typ na tym samym wierszu, nie osobna tabela. `TranslationReadModel` dołącza `SubmittedBy`/`ApprovedBy`
(`TranslatorReadModel`), żeby pokazać nazwy (ADR-0004). Query handler **nigdy** nie dotyka modelu
zapisu.

Tabele (PostgreSQL, schemat `translation`): `GameVersions`, `Translations`, `TranslationProposals`,
`Translators`, `TranslationArtifacts`, `TranslationSaves`, `GlossaryEntries`, `GlossaryChanges`,
`CatalogEntries`, `CatalogTextSlots`, `CompanionDatasets`. Trzy ostatnie to katalog treści gry z plików LOTRO Companion (ADR-0086).

---

## Obsługa błędów

- **Monady** `Result` / `Result<T>` / `Maybe<T>` (`SharedKernel.Monads`). Reguła biznesowa, która może
  zawieść, zwraca `Result.Failure(Error)`; brak wartości to `Maybe.None`.
- **`Error`** = `(Code, Message, Type)`. Fabryki w `DomainErrors.*` (`…Domain/Core/Errors/*`):
  `BaseDomainErrors` (prywatne helpery, np. `Required`, `TooManyCharacters`, `AlreadyHasBeenTaken`,
  `InvalidOperation`, `HasNotBeenFound`, `TooManySegments`) i pliki per agregat
  (`TranslationAggregateDomainErrors`, w nim też `TranslationProposalEntity`,
  `GameVersionAggregateDomainErrors`, `TranslatorAggregateDomainErrors`, `CatalogEntryAggregateDomainErrors`,
  `CompanionDatasetAggregateDomainErrors`). Klasy błędów katalogu nie mają końcówki `Entity`, bo tej rzeczy nigdy
  nie nazywamy „entity" (ADR-0086 §9).
- **Mapowanie na HTTP** (`…API/Extensions/ErrorExtensions.cs`): `Validation→400`, `NotFound→404`,
  `Forbidden→403`, `DataConflict→422`, `Conflict→409`, `TooManyRequests→429`, reszta→`500`; jako `ProblemDetails`
  z `errorCode`. Szczegóły: [API.md §Error contract](API.md#5-error-contract-problemdetails).
- **Guardy** (`Ensure.NotEmpty`, `ArgumentNullException.ThrowIfNull`,
  `ArgumentException.ThrowIfNullOrWhiteSpace`) rzucają wyjątek. Są tylko na błędy programisty.

Pełny katalog reguł z lokalizacjami: [INVARIANTS.md](INVARIANTS.md).

---

## Struktura projektu

```
src/TranslationSystem/
  LotroKoniecDev.TranslationSystem.Primitives                 # strongly-typed ID + enumy (bez zależności domenowych)
  LotroKoniecDev.TranslationSystem.Domain                     # agregaty, VO, serwisy domenowe, DomainErrors
  LotroKoniecDev.TranslationSystem.ReadModels                 # płaskie read modele
  LotroKoniecDev.TranslationSystem.ReadModels.EntityFramework # konfiguracje EF read modeli (te same tabele)
  LotroKoniecDev.TranslationSystem.Projections                # PrecomputedTranslationFile + IPrecomputedTranslationFileStore
  LotroKoniecDev.TranslationSystem.Persistence                # Write/Read DbContext, repozytoria, konfiguracje EF, migracje
  LotroKoniecDev.TranslationSystem.Contracts                  # DTO request/response (używane przez Frontend)
  LotroKoniecDev.TranslationSystem.API                        # endpointy VSA (Features/<Obszar>/<Akcja>.cs), Auth, HATEOAS, parsing
```

## Wzorce projektowe

- **Vertical Slice Architecture** — spójność per feature zamiast warstw technicznych.
- **Slim SRP handlers bez mediatora (ADR-0001)** — rekord + handler + walidator, jawna rejestracja
  zamkniętego interfejsu w `…API/ApiDependencyInjection.cs`.
- **CQRS read/write split (ADR-0002).**
- **Value Object + strongly-typed ID** — brak prymitywnej obsesji.
- **Result/Maybe monad** — błędy jako wartości.
- **Projekcja do odczytu (ADR-0007)** — projekcja ≠ agregat; `Store` ≠ `Repository`.
- **Przebudowa w tle z debounce (ADR-0021)** — zapis daje sygnał, worker zbiera sygnały i przebudowuje
  artefakt.
- **Leniwe, idempotentne tworzenie profilu (ADR-0004, aneks 2026-06-24)** — profil tłumacza powstaje
  przy pierwszym uwierzytelnionym żądaniu, a wynik jest w cache.
