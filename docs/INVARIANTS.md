# Invarianty biznesowe — LotroKoniecDev TMS

> **Katalog reguł, które TMS egzekwuje w kodzie** (warstwa Domain, serwis domenowy, walidatory
> i handlery aplikacji, konfiguracja Auth). Kod jest źródłem prawdy dla tego dokumentu, a wiki dla
> reguł biznesowych (`CLAUDE.md` → „Source of truth").
>
> Zakres: kontekst **TMS** (`src/TranslationSystem/**` + `src/AuthSystem/**`). Patcher
> (`src/Patcher/**`) ma własny model i nie jest tu opisany. Lokalizacja to plik; numery linii
> szybko się dezaktualizują, więc ich nie podajemy.

## Jak czytać ten dokument

- **Invariant** = reguła, która zawsze musi być prawdziwa w danym punkcie cyklu życia.
- Gdzie reguła jest egzekwowana:
  - 🟢 **Domena** — encja, value object, serwis domenowy (twardy invariant, nie do obejścia).
  - 🔵 **Aplikacja** — walidator FluentValidation, handler, konfiguracja (reguła wejścia, poza agregatem).
- **Guard vs Result:** `Ensure.*` / `ArgumentNullException` / `ArgumentException` **rzucają wyjątek**
  (błąd programisty). Reszta zwraca `Result.Failure(Error)` (błąd dla użytkownika, mapowany na
  `ProblemDetails` — [API.md §5](API.md#5-error-contract-problemdetails)).
- ⚠️ = miejsce, w którym kod może zaskoczyć — zebrane w [sekcji 12](#12-rozbieżności-i-rzeczy-warte-uwagi).
- **Walidatory są tylko dla komend** (house rule); zapytania walidują się w handlerze.

---

## Spis treści

0. [Konwencje przekrojowe](#0-konwencje-przekrojowe)
1. [Translation — maszyna stanów i cykl życia](#1-translation--maszyna-stanów-i-cykl-życia)
2. [Translation — Value Objects](#2-translation--value-objects)
3. [GameVersion — maszyna stanów i wartość](#3-gameversion--maszyna-stanów-i-wartość)
4. [Translator — tożsamość i prowizjonowanie](#4-translator--tożsamość-i-prowizjonowanie)
5. [PrecomputedTranslationFile — projekcja dystrybucyjna](#5-precomputedtranslationfile--projekcja-dystrybucyjna)
6. [Serwis domenowy — TranslationDiffService](#6-serwis-domenowy--translationdiffservice)
7. [Aplikacja — import](#7-aplikacja--import)
8. [Aplikacja — translations (zapis / approve / odczyty)](#8-aplikacja--translations-zapis--approve--odczyty)
9. [Aplikacja — game versions](#9-aplikacja--game-versions)
10. [Aplikacja — dystrybucja pliku](#10-aplikacja--dystrybucja-pliku)
11. [AuthSystem — uwierzytelnianie](#11-authsystem--uwierzytelnianie)
12. [Rozbieżności i rzeczy warte uwagi](#12-rozbieżności-i-rzeczy-warte-uwagi)
13. [Katalog treści gry](#13-katalog-treści-gry)
14. [Glosariusz](#14-glosariusz)

---

## 0. Konwencje przekrojowe

| # | Invariant | Reguła | Lokalizacja |
|---|-----------|--------|-------------|
| INV-0.1 | 🟢 Błędy biznesowe są **wartościami**, nie wyjątkami | Reguła, która może zawieść dla użytkownika, zwraca `Result.Failure(Error)`/`Maybe.None`. `Ensure.*` / `ArgumentNullException` / `ArgumentException` rzucają — tylko na błędy programisty. | całe Domain |
| INV-0.2 | 🟢 Brak prymitywnej obsesji | Koncept z ograniczeniem lub tożsamością to `ValueObject` albo strongly-typed ID (`FragmentKey`, `TranslationSource`, `LotroNotationVersion`, `DisplayName`, `Email`, `CatalogEntryDid`, `CatalogEntryName`, `*Id`). | `Domain/Aggregates/**/ValueObjects` |
| INV-0.3 | 🟢 Walidacja string-VO: **pustość → trim → długość → format** | Najpierw `IsNullOrWhiteSpace` na surowej wartości, potem `Trim()`, potem długość, potem regex lub gramatyka (`LotroNotationVersion` sprawdza jeszcze liczbę członów przed długością). Teksty katalogu mają przed tym jeszcze czyszczenie znaków (INV-13.4). Skutek: same spacje dają `NullOrEmpty`/`InvalidFormat` (a przy `CatalogEntryCategory`, która jest opcjonalna, `Blank`), nigdy `LongerThanAllowed`. | `LotroNotationVersion.cs`, `DisplayName.cs`, `Email.cs`, VO katalogu |
| INV-0.4 | 🟢 Strongly-typed ID to **GUID v7** | Wszystkie `*Id` (`TranslationId`, `TranslationProposalId`, `GameVersionId`, `TranslatorId`, `PrecomputedTranslationFileId`, `CatalogEntryId`, `CatalogTextSlotId`, `CompanionDatasetId`, `GlossaryEntryId`, `GlossaryChangeId`, `IdentityId`) powstają przez `Guid.CreateVersion7()` (uporządkowane w czasie) i w JSON są gołym stringiem GUID (ADR-0010). | `Primitives/**`, `SharedKernel/StronglyTypedIds` |
| INV-0.5 | 🟢 Zmiany encji ze znacznikiem czasu stemplują `UpdatedAt`/`GeneratedAt` | Metody zachowań ustawiają `now` z `TimeProvider` (projekcja: `TryRefreshAsync` w store stempluje `GeneratedAt`). `Translation.UpdatedAt` nigdy się nie cofa: zapis z czasem wcześniejszym niż zapisany przesuwa go o mikrosekundę do przodu, bo import bierze czas przed długą transakcją, a powtórka zatwierdzenia (INV-1.11) tego wymaga (spec 0014, „Retries”). Ten sam czas dostaje każda propozycja, którą zapis dodaje, zastępuje albo zatwierdza. `Translator` nie ma znacznika zmian — tylko niezmienny `ProvisionedAt`. | `Translation.cs`, `IPrecomputedTranslationFileStore.cs` |
| INV-0.6 | 🔵 Endpointy są **autoryzowane domyślnie** | Fallback policy wymaga zalogowanego użytkownika. Publiczne endpointy mają jawne `AllowAnonymous`: dokument usług `GET /`, pobranie pliku i `GET /progress`. Autor zmiany jest brany z tokena, nigdy z body. | `ApiDependencyInjection.cs` (`AddAuthorizationPolicies`) |
| INV-0.7 | 🔵 ⚠️ Odpowiedź API tłumaczeń dla callera bez użytkownika **nie zawiera nazwy ani id żadnej osoby** | Caller bez użytkownika to brak tokena albo odrzucony (np. wygasły) token (decyzja właściciela w #1543), a także token usługi: jego `sub` to id klienta, nie GUID, więc nie wskazuje użytkownika. Dziś żaden publiczny endpoint nie czyta danych osób: lista tłumaczeń i katalog są tylko dla zalogowanych (INV-8.7, INV-13.18). Regulamin udostępnia tłumaczenie bez oznaczania autorstwa fragmentów. Reguła dotyczy API tłumaczeń: serwer logowania celowo mówi gościowi, że nazwa użytkownika jest zajęta. Nowy anonimowy endpoint też jej przestrzega. | `GetTranslationFile.cs`, `GetPublicProgress.cs` |

---

## 1. Translation — maszyna stanów i cykl życia

**Statusy (`TranslationStatus`):** `Untranslated`, `Draft`, `Approved`, `NeedsReview`,
`NothingToTranslate` (+ `Unset`, nigdy nieustawiany). Wiersz powstaje jako **`Untranslated`**, a gdy w
angielskim nie ma nic do przetłumaczenia, jako **`NothingToTranslate`** (#1421). **Jeden enum, bez osobnej flagi
unieważnienia**, więc nielegalnej kombinacji (np. „Approved i unieważniony") nie da się zapisać
(spec 0001 Q6). Unieważnienie *jest* przejściem do `NeedsReview`.

### Dozwolone przejścia

| Z | Do | Metoda | Warunki / efekt |
|---|----|--------|-----------------|
| (nowy) | `Untranslated` albo `NothingToTranslate` | `Create` | samo angielskie źródło, które rozstrzyga o statusie (INV-1.2); stempluje `IntroducedInVersion` |
| `Untranslated` ↔ `NothingToTranslate` | według nowego angielskiego | `ApplySourceChange` | tylko wiersz bez polskiego; `PreviousSourceText` zostaje pusty (#1421) |
| `Untranslated` | `NothingToTranslate` | `ApplyNothingToTranslateRule` | wiersz sprzed #1421, także miękko usunięty, gdy angielski pasuje do reguły; tylko w tę stronę, z kroku uruchamianego ręcznie (#1822); nigdy wiersz z odesłanym tekstem (INV-1.15) |
| `Untranslated`/`Draft` bez tekstu w grze | `Draft` | `Propose` | nowa oczekująca propozycja; `Approved` i `NeedsReview` zostają (INV-1.7, #1384) |
| `Draft`/`NeedsReview`/`Approved` | `Approved` | `Approve` | zatwierdza wskazaną propozycję (też oczekującą poprawkę zatwierdzonego wiersza i starszą zatwierdzoną wersję, #50); wymaga polskiego z liczbą znaczników obecnego angielskiego (INV-1.14) i nieusuniętego wiersza; czyści `PreviousSourceText` |
| `Draft`/`Approved` | `NeedsReview` | `ApplySourceChange` | unieważnienie: zamraża `PreviousSourceText` |
| `Draft`/`NeedsReview` bez tekstu w grze | `Untranslated` | `Reject` | odesłanie ostatniego polskiego tekstu (#1345), także gdy w angielskim nie ma nic do przetłumaczenia; czyści `TranslatedText`, `SubmittedById` i `PreviousSourceText`. Wiersz z tekstem w grze zachowuje status i tekst |

| # | Invariant | Reguła | Błąd / lokalizacja |
|---|-----------|--------|--------------|
| INV-1.1 | 🟢 `FragmentKey` (tożsamość) jest **niezmienny** | Tylko `get`, ustawiany w konstruktorze; taki sam we wszystkich wersjach gry. | `Translation.cs` |
| INV-1.2 | 🟢 Wiersz rodzi się bez polskiego: `Untranslated`, a gdy nie ma w nim nic do przetłumaczenia, `NothingToTranslate` | Konstruktor domenowy pyta `NothingToTranslateRule` o angielski (#1421; wiki `Mechanizm-diff`). Reguły nie omija żaden import, bo także `COPY` zapisuje status z agregatu. | `Translation.cs`, `NothingToTranslateRule.cs` |
| INV-1.3 | 🟢 `ApplySourceChange` unieważnia polski **tylko** z `Draft`/`Approved` | Wtedy `PreviousSourceText = Source.Text` i `Status → NeedsReview`. Wiersz bez polskiego dostaje status od nowa, według nowego angielskiego (`Untranslated` albo `NothingToTranslate`, #1421); wiersz z polskim nigdy nie dostaje `NothingToTranslate`. Zawsze nadpisuje `Source`, czyści miękkie usunięcie i stempluje `LastSourceChangeInVersion`. | `Translation.cs` |
| INV-1.4 | 🟢 ⚠️ `PreviousSourceText` **zamrożony** — kolejne zmiany źródła na `NeedsReview` go nie nadpisują | Tłumacz dalej widzi angielski pierwszego unieważnienia. Od #1384 zapis zostawia `NeedsReview`, więc po nowym tłumaczeniu i kolejnej zmianie angielskiego panel pokazuje ten pierwszy angielski, a nie ten, pod który napisano obecny polski (decyzja właściciela z 29.11.2026, spec 0014). | `Translation.cs` |
| INV-1.5 | 🟢 `MarkRemoved` to **miękkie** usunięcie | Ustawia `RemovedInVersion`; wiersz wypada z pracy i z pliku, nigdy nie jest kasowany. `IsRemoved => RemovedInVersion is not null`. | `Translation.cs` |
| INV-1.6 | 🟢 `Restore` zachowuje poprzedni status | Czyści tylko `RemovedInVersion`; status (także `Approved`) zostaje, bo stary polski nadal pasuje. | `Translation.cs` |
| INV-1.7 | 🟢 `Propose`: **każdy zapis to propozycja** (spec 0014, #1384) | Nowa propozycja czeka i zastępuje poprzednią oczekującą. Wiersz z tekstem w grze zostaje `Approved` (tekst w grze się nie zmienia), `NeedsReview` zostaje `NeedsReview`, a wiersz bez tekstu w grze dostaje `Draft`; `TranslatedText` i `SubmittedById` zmieniają się tylko na wierszu bez tekstu w grze. Pusty tekst, dłuższy niż `DatFormatConstants.MaxTranslatedTextLength` (32767) albo z inną liczbą znaczników `<--DO_NOT_TOUCH!-->` niż obecny angielski rzuca wyjątek — to guard programisty za walidatorem i za sprawdzeniem w handlerze (ADR-0043, #1437). Zapisany tekst traci końcowe znaki nowej linii (CR/LF), gdy angielski nie kończy się nową linią (#1476, `TranslationSource.RemoveTrailingLineBreaksFrom`); guardy liczą tekst w postaci wysłanej. Tekst ze znakiem, którego gra nie używa (INV-8.1b), też rzuca wyjątek, bo handler usuwa te znaki wcześniej. Dla tekstu, który wiersz już pokazuje (`Translation.Shows`), handler w ogóle nie woła `Propose` (INV-8.1c). | `Translation.cs` |
| INV-1.8 | 🟢 Nie zatwierdzisz wiersza **bez polskiej treści** | `Approve` na pustym `TranslatedText` → błąd. | `TranslationEntity.CannotApproveWithoutTranslation` |
| INV-1.9 | 🟢 Nie zatwierdzisz wiersza **miękko usuniętego** | `Approve` na `IsRemoved` → błąd. | `TranslationEntity.CannotApproveRemoved` |
| INV-1.10 | 🟢 `Approve` czyści unieważnienie | → `Approved`, stempluje recenzenta, `PreviousSourceText = null`, `LiveProposalId` wskazuje zatwierdzoną propozycję — wiersz wraca do zbioru dystrybucji. Zatwierdzenie tekstu w grze ponownie (po zmianie angielskiego) i przywrócenie starszej wersji (#50) dodają kopię zatwierdzoną od razu (`ApprovedAgain`, `OlderVersionPutBack`): autorem zostaje autor kopiowanego tekstu, a oczekująca propozycja dalej czeka. | `Translation.cs` |
| INV-1.11 | 🟢 ⚠️ `Approve` wskazuje **propozycję** i `UpdatedAt`, który widział recenzent (spec 0014) | Wolno wskazać oczekującą propozycję, tekst w grze wiersza „Do ponownego sprawdzenia” albo starszą zatwierdzoną wersję tego wiersza (przywrócenie, #50). Wiersz zmieniony od tamtej chwili, propozycja zastąpiona, propozycja innego wiersza albo ta, która sama jest w grze na zatwierdzonym wierszu, → 409. Starszą wersję o tym samym tekście co obecny wolno przywrócić. Powtórka własnego zatwierdzenia albo przywrócenia, które już weszło, → 204 bez zapisu. | `TranslationEntity.StaleProposal` (409) |
| INV-1.13 | 🟢 Najwyżej **jedna oczekująca** propozycja na wiersz | Indeks unikalny częściowy `IX_TranslationProposals_OneWaitingPerTranslation`, zadeklarowany w konfiguracji EF; EF zapisuje „zastąpiona” przed nową oczekującą. Dwa zapisy naraz: drugi dostaje 409, nigdy 500. Wiersz i jego propozycje są czytane jednym zapytaniem (ADR-0078), więc zapis, który wszedł po odczycie, kończy się na tym indeksie albo na `xmin` wiersza. `ChangedMeanwhile` zostaje w domenie jako zabezpieczenie; wysłać go może już tylko poprzednia wersja aplikacji. | `Db.ConcurrencyConflict` (409, `TranslationProposalConflictExceptionHandler`, `DbUpdateConcurrencyExceptionHandler`), `TranslationEntity.ChangedMeanwhile` (409, `Translation`, tylko poprzednia wersja) |
| INV-1.14 | 🟢 Nie zatwierdzisz i nie przywrócisz tekstu z **inną liczbą znaczników** `<--DO_NOT_TOUCH!-->` niż obecny angielski (#1524, przywrócenie: #50) | `Approve` liczy znaczniki wskazanej propozycji, nie `TranslatedText`. To jedno miejsce dla każdego tekstu, który trafia do gry, po sprawdzeniach INV-1.8, 1.9 i 1.11, więc powtórka własnego zatwierdzenia dalej daje 204. Angielski mógł się zmienić po zatwierdzeniu starszej wersji, a wiersz z inną liczbą patcher pomija. Odmowa nic nie zmienia. | `TranslationEntity.TranslatedText.PlaceholderCountMismatch` (400, `Translation.cs`) |
| INV-1.15 | 🟢 Odesłać można tylko **oczekującą** propozycję, zawsze z powodem i nigdy swoją (#1345, spec 0014) | `Reject` sprawdza po kolei: wiersz usunięty, czy wskazana propozycja czeka (wtedy reguła autora), powtórka własnego odesłania, a na końcu konflikt. Powód to VO `TranslationRejectionReason`: po wyczyszczeniu niepusty i do **1000** znaków; `CHECK` w bazie wymaga go dokładnie przy wyniku `Rejected`. `RejectedProposalId` wskazuje odesłany tekst, dopóki nie przyjdzie nowy zapis albo zatwierdzenie (także przywrócenie), albo import, po którym nie ma nic do przetłumaczenia. Powtórka → 204, pierwszy powód zostaje. Odesłanego tekstu nie da się potem zatwierdzić ani przywrócić. | `TranslationEntity.CannotRejectRemoved` (422), `TranslationProposal.OwnProposal` (403), `TranslationEntity.StaleProposal` (409), `TranslationProposalEntity.RejectionReason.*` (400) (`Translation.cs`) |

---

## 2. Translation — Value Objects

| Value Object | Reguła | Dokładna wartość | Błąd |
|--------------|--------|------------------|------|
| **FragmentKey** | `FileId` dodatni, `GossipId` nieujemny; tożsamość `(FileId, GossipId)` | `FileId > 0`, `GossipId >= 0` | `TranslationEntity.FileId.Invalid` / `TranslationEntity.GossipId.Invalid` (`FragmentKey.cs`) |
| **TranslationSource** | `Text` + `ArgsOrder` + `ArgsId` jako **jedna** wartość; `Text` nie może być `null` (guard) | pusta kolumna args i `NULL` → `null` | `ArgumentNullException` na `text` (programista) |

| # | Invariant | Reguła | Lokalizacja |
|---|-----------|--------|-------------|
| INV-2.1 | 🟢 ⚠️ `GossipId == 0` jest **legalny** | Parser patchera nie ma dolnej granicy; tylko liczba ujemna to uszkodzone dane. Jeden prawdziwy wiersz nie może wywalić całego importu. | `FragmentKey.cs` |
| INV-2.2 | 🟢 ⚠️ Zmiana struktury argumentów = zmiana znaczenia | Równość `TranslationSource` obejmuje `Text` **oraz** obie kolumny args, więc diff traktuje samą zmianę placeholderów jako zmianę źródła (spec 0001). | `TranslationSource.cs` |
| INV-2.3 | 🟢 `NULL`/pusta kolumna args → `null` | `NormalizeArgs`: `IsNullOrWhiteSpace` lub `NULL` (bez względu na wielkość liter) → `null`, żeby „brak" i „NULL" nie liczyły się jako zmiana. | `TranslationSource.cs` |
| INV-2.4 | 🟢 Puste źródło jest legalne i przechodzi round trip | Pusty fragment to poprawna treść gry; `text` nie może być tylko `null` (guard). | `TranslationSource.cs` |

---

## 3. GameVersion — maszyna stanów i wartość

**Statusy (`GameVersionStatus`):** `Unprocessed`, `Processed`, `Superseded` (+ `Unset`, nigdy
nieustawiany). Wersja powstaje jako **`Unprocessed`**.

| # | Invariant | Reguła | Błąd |
|---|-----------|--------|------|
| INV-3.1 | 🟢 Wersja rodzi się jako `Unprocessed` | Konstruktor ustawia `Status = Unprocessed`. | `GameVersion.cs` |
| INV-3.2 | 🟢 `Superseded` **nigdy** nie zostanie przetworzony | `MarkAsProcessed` na `Superseded` → błąd; każdy inny status → `Processed` (ponowny import do `Processed` jest dozwolony i nic nie zmienia). | `GameVersionEntity.SupersededCannotBeProcessed` |
| INV-3.3 | 🟢 `Processed` **nie wraca** do `Superseded` | `MarkSuperseded` na `Processed` → błąd (zrobionej pracy nie cofamy). `Unprocessed` z niższym numerem są oznaczane hurtem, gdy wersja z wyższym zostaje przetworzona. | `GameVersionEntity.ProcessedCannotBeSuperseded` |
| INV-3.4 | 🟢 ⚠️ Porządek wersji to **numer**, nie data | „Starsza wersja" = z niższym numerem (`LotroNotationVersion.CompareTo`; ADR-0089, wiki „Wersja gry"). `DetectedAt` jest niezmienne i mówi tylko, kiedy admin wpisał wersję. | `GameVersion.cs` |
| INV-3.9 | 🟢 Nowa wersja idzie **do przodu** | `Create` dostaje cały rejestr i odrzuca numer, który nie jest wyższy od każdego zarejestrowanego, bez względu na ich status i datę. Zajęty numer ma pierwszeństwo: dostaje `AlreadyTaken`. Pusta lista = nie ma z czym porównać. Za wysoki numer przechodzi i wychodzi na jaw dopiero przy następnej rejestracji (ADR-0089). | `GameVersionEntity.NotHigherThanEarlierVersions` |
| INV-3.10 | 🟢 ⚠️ Błędny numer da się **poprawić**, w każdym statusie | `Renumber` zmienia tylko numer. Nowy musi być wolny, wyższy od wersji zarejestrowanych wcześniej i niższy od zarejestrowanych później; tylko tu data służy jako dowód kolejności. Ten sam numer → sukces bez zmian (ADR-0089). | `GameVersionEntity.NotHigherThanEarlierVersions` / `.NotLowerThanLaterVersions` / `.LotroNotationVersion.AlreadyTaken` |
| INV-3.7 | 🟢 `Processed` nie może być **usunięta**; `Unprocessed`/`Superseded` mogą | `EnsureCanBeDeleted` na `Processed` → błąd: tylko do tej wersji był import, więc wskazują na nią tłumaczenia (spec 0001). Pozostałe nie miały importu, więc ich usunięcie zwalnia numer wersji (#624). Warunek między agregatami sprawdza handler (INV-9.6). | `GameVersionEntity.ProcessedCannotBeDeleted` |

| Value Object | Reguła | Dokładna wartość | Błąd |
|--------------|--------|------------------|------|
| **LotroNotationVersion** | niepuste, liczba członów, długość, gramatyka `digits(.digits)*`, **forma kanoniczna** | od 1 do **3** członów; max **11** znaków (surowych) | `GameVersionEntity.LotroNotationVersion.NullOrEmpty` / `.MoreSegmentsThanAllowed` / `.LongerThanAllowed` / `.InvalidFormat` (`LotroNotationVersion.cs`) |

| # | Invariant | Reguła | Lokalizacja |
|---|-----------|--------|-------------|
| INV-3.5 | 🟢 ⚠️ Forma kanoniczna — `48` = `48.0` = `48.0.0` | Końcowe zerowe człony są obcinane, wiodące zera w członie usuwane (`047` → `47`). Zera w środku (`47.0.1`) zostają. Takie VO są równe (ADR-0003). | `LotroNotationVersion.cs` |
| INV-3.6 | 🟢 ⚠️ Długość liczona na **surowym** wejściu | `>11` znaków odrzucone niezależnie od obcinania zer — forum publikuje krótkie, 2-3-członowe wersje. | `LotroNotationVersion.cs` |
| INV-3.8 | 🟢 ⚠️ Najwyżej **trzy człony**, liczone na surowym wejściu | Czwarty człon → `MoreSegmentsThanAllowed`, także gdy po obcięciu zer zostałoby mniej (`47.1.0.0` odrzucone). Reguła z wiki (ADR-0003, aneks 2026-08-28). | `LotroNotationVersion.cs` |

---

## 4. Translator — tożsamość i prowizjonowanie

Lokalny profil zalogowanego użytkownika (ADR-0004). `IdentityId` to jedyna referencja do AuthSystem
między kontekstami.

| # | Invariant | Reguła | Lokalizacja |
|---|-----------|--------|-------------|
| INV-4.1 | 🟢 `IdentityId` niezmienny, wymagany | Tylko `get`; `Create` wymaga `Ensure.NotEmpty(identityId)`. | `Translator.cs` |
| INV-4.2 | 🟢 `RefreshProfile` kopiuje bieżące claimy | Odświeża `DisplayName`/`Email` (bez znacznika czasu); `null` email **czyści** wcześniejszy. Provisioner woła ją tylko, gdy claimy się zmieniły. Przemianowane konto nadąża samo. | `Translator.cs`, `TranslatorProvisioner.cs` |
| INV-4.3 | 🔵 `Translators.IdentityId` **unikalny** (klucz idempotencji) | Unikalny indeks w bazie daje jeden wiersz na tożsamość także przy wyścigu. | `TranslatorConfiguration.cs` |
| INV-4.4 | 🔵 Prowizjonowanie **leniwe i idempotentne** przy pierwszym uwierzytelnionym **żądaniu** (ADR-0004, aneks 2026-06-24) | `TranslatorProvisioningMiddleware` woła `ProvisionCurrentAsync` na każdym uwierzytelnionym żądaniu; błąd jest logowany i nie blokuje odczytu. Handlery zapisu prowizjonują same i zwracają błąd. Get-or-create po `IdentityId`; przy `DbUpdateException` (wyścig dwóch pierwszych żądań) odpina swój insert i czyta zapisany wiersz. Wynik tożsamość → `TranslatorId` jest w `HybridCache` (TTL 5 min, odcisk claimów; błąd nigdy nie trafia do cache — PERF-07). | `TranslatorProvisioningMiddleware.cs`, `TranslatorProvisioner.cs` |
| INV-4.5 | 🔵 Brak tożsamości w tokenie → `Forbidden` | Gdy `MaybeIdentityId.HasNoValue`. | `Translators.Unauthenticated` (`TranslatorProvisioner.cs`) |
| INV-4.6 | 🔵 ⚠️ `DisplayName` = claim `name`, a gdy go brak — `email` | Token zawsze niesie co najmniej jeden; brak obu → błąd walidacji VO. Błędny email daje po prostu brak emaila (zapis się udaje). | `TranslatorProvisioner.cs` |
| INV-4.7 | 🔵 Usunięcie konta w AuthSystem zdejmuje osobę z profilu (ADR-0065) | Konsument wiadomości `account.erased` woła `Erase()`: `DisplayName` = `Usunięte konto`, `Email` = `null`. Profil i jego tłumaczenia zostają; powtórka nic nie zmienia. | `Translator.cs`, `AccountErasedConsumer.cs`, `EraseTranslatorProfile.cs` |

| Value Object | Reguła | Dokładna wartość | Błąd |
|--------------|--------|------------------|------|
| **DisplayName** | niepuste, max długość (po trim) | **150** | `TranslatorEntity.DisplayName.NullOrEmpty` / `.LongerThanAllowed` (`DisplayName.cs`) |
| **Email** (opcjonalny) | niepuste, max długość, regex | **250**, `^[^@\s]+@[^@\s]+\.[^@\s]+$` | `TranslatorEntity.Email.InvalidFormat` / `.LongerThanAllowed` (`Email.cs`) |

---

## 5. PrecomputedTranslationFile — projekcja dystrybucyjna

| # | Invariant | Reguła | Lokalizacja |
|---|-----------|--------|-------------|
| INV-5.1 | 🟢 ⚠️ To `Entity`, **nie** `AggregateRoot` | Nie broni żadnej reguły; jest wyliczany i można go odbudować; typ niezmienny. Zapisuje go `IPrecomputedTranslationFileStore` (Store ≠ Repository; ADR-0007). | `PrecomputedTranslationFile.cs` |
| INV-5.2 | 🟢 Jeden wiersz na język (klucz naturalny) | Store aktualizuje po `Language`: `TryRefreshAsync` = jeden `UPDATE` w miejscu, bez ładowania starej, wielomegabajtowej treści (PERF-04); `Insert` tylko dla pierwszego wiersza języka. | `PrecomputedTranslationFile.cs`, `IPrecomputedTranslationFileStore.cs` |
| INV-5.3 | 🔵 Plik = wiersze **`Approved` i nieusunięte**, sort `FileId` → `GossipId` | Przebudowa po każdym zapisie, który zmienia zbiór dystrybucji (import, approve, bulk approve; zapis i kopia do identycznych nigdy, bo nie zmieniają tekstu w grze — spec 0014) — **w tle, z debounce** (ADR-0021). Handler po commicie daje sygnał `ITranslationFileRebuildScheduler`; worker zbiera sygnały (okno domyślnie 2 s, max 5 min) i robi jedną przebudowę naraz. Pobranie może chwilę „gonić" commit. | `PrecomputedTranslationFileProjector.cs`, `TranslationFileRebuildScheduler.cs`, `TranslationFileRebuildSettings.cs` |
| INV-5.4 | 🔵 Kolumna `approved` zawsze `1`, końce linii CRLF | Zapis zgodny bajt w bajt z writerem patchera (golden fixture + round trip). ETag = hex SHA-256 treści i jest też hashem integralności po stronie patchera (AUDIT-SEC-01): algorytm i format zmienia się tylko razem z patcherem. | `TranslationFileSerializer.cs` |

---

## 6. Serwis domenowy — TranslationDiffService

Czysty diff (`static class`, `ComputePlanAsync`) uploadu z zapisanym stanem, po tożsamości fragmentu.
Pracuje na wierszach wartości (spec 0006): mapa klucz → `SourceHash` kontra strumień
`StoredSourceDigest`, porównanie hash do hasha, bez tekstów źródeł i bez agregatów. **Nie dotyka
bazy** — handler wykonuje plan, gdy przejdzie guard truncacji.

| # | Invariant | Reguła | Lokalizacja |
|---|-----------|--------|-------------|
| INV-6.1 | 🟢 Pięć rozłącznych wyników na wiersz | **Added** (para nieznana) · **Source-changed** (inny hash) · **Removed** (zapisana para nieobecna) · **Restored** (usunięta para wraca z identycznym źródłem) · **Unchanged**. | `TranslationDiffService.cs` |
| INV-6.2 | 🟢 Unieważnienie liczy się tylko, gdy wiersz **miał polski** | `HasPolish` = `Draft`/`Approved`/`NeedsReview`. | `TranslationDiffService.cs` |
| INV-6.3 | 🟢 `RemovedFraction` = 0 przy pierwszym imporcie | Brak aktywnych wierszy ⇒ mianownik 0 ⇒ ułamek 0; guard truncacji nie zadziała na pierwszym wczytaniu. | `TranslationDiffPlan.cs` |
| INV-6.4 | 🟢 `Removed` liczy tylko aktywne, nieobecne pary | `!stored.IsRemoved` i klucza nie ma w uploadzie. | `TranslationDiffService.cs` |
| INV-6.5 | 🟢 ⚠️ Echo naszego polskiego to nie zmiana źródła (spec 0012) | Gdy przychodzący hash różni się od źródła, ale równa się `StoredSourceDigest.EchoHash` (obecny polski wiersza), wiersz liczy się jako `Unchanged` (albo `Restored`, jeśli był usunięty). `EchoedCount` służy tylko do raportu. | `TranslationDiffService.cs`, `TranslationDiffPlan.cs` |

---

## 7. Aplikacja — import

`POST /api/v1/game-versions/{id}/import` (admin). Walidator komendy + handler; dwa przebiegi po
strumieniu (spec 0006): pierwszy waliduje i liczy diff bez zapisu, drugi wykonuje plan w **jednej
atomowej transakcji** (COPY dla dodanych, zmiany w porcjach dla reszty — ADR-0011; wszystko albo
nic, ponowny upload jest idempotentny). Błędy importu to `DataConflict` → **422**.

| # | Invariant | Reguła | Błąd |
|---|-----------|--------|------|
| INV-7.1 | 🔵 `GameVersionId` niepusty, `FileStream` nie-null (i z możliwością przewijania) | Walidator komendy. Endpoint daje strumień, który można przewinąć (bufor multipart; kopia do pliku tymczasowego jako zapas). | `ImportExportedTexts.cs` |
| INV-7.2 | 🔵 Nieznana wersja → `NotFound` (404) | Odczyt z repozytorium przed parsowaniem. | `GameVersionEntity.NotFound` (`ImportExportedTexts.cs`) |
| INV-7.3 | 🔵 Plik z błędami parsowania jest odrzucony | Ucięty plik nie może udawać masowego usunięcia; komunikat zbiera do 100 błędów linii. Błędem parsowania jest też niepoprawny UTF-8 i `source_digest`, który nie pasuje do wiersza (ADR-0047). | `Import.ParseFailed` (`ImportExportedTexts.cs`, `ImportErrors.cs`, `TranslationExportParser.cs`) |
| INV-7.4 | 🔵 Pusty upload jest odrzucony | Plik bez wierszy nie oznaczy wersji jako przetworzonej. | `Import.EmptyUpload` (`ImportErrors.cs`) |
| INV-7.5 | 🔵 Błędny wiersz albo powtórzony klucz odrzuca cały import | Walidacja VO dla każdego wiersza + sprawdzenie unikalności klucza przy budowie mapy klucz → hash. | `Import.InvalidRow` / `Import.DuplicateFragmentKey` (`ImportExportedTexts.cs`) |
| INV-7.6 | 🔵 ⚠️ Usunięcie > **20%** aktywnych jest blokowane bez override | `RemovedFraction > MaxRemovedFractionWithoutOverride` (domyślnie `0.20`) bez `allowMassRemoval=true` → błąd, na pełnym planie, przed jakimkolwiek zapisem. | `Import.MassRemovalBlocked` (`ImportExportedTexts.cs`, `ImportSettings.cs`) |
| INV-7.7 | 🔵 Status `Processed` zmienia się w **tej samej** transakcji co diff | Przejście jest sprawdzane przed zapisem (superseded → 422 bez zapisu), a zmiana statusu commituje się z ostatnim zapisem transakcji. Potem **planowana** jest przebudowa artefaktu (debounce, ADR-0021). | `ImportExportedTexts.cs` |
| INV-7.8 | 🔵 Przetworzenie wersji **zastępuje** starsze `Unprocessed` | W tej samej transakcji każda wciąż nieprzetworzona wersja z niższym numerem dostaje `MarkSuperseded` — od tej chwili import do niej jest odrzucany (INV-3.2). Lista trafia do `warnings`. | `ImportExportedTexts.cs` |
| INV-7.9 | 🔵 Upload ma limit rozmiaru | `RequestSizeLimit` = `Import:MaxUploadBytes` (domyślnie **256 MB**, `ImportUploadLimits.MaxUploadBytes`); większy plik → **413**. | `ImportExportedTexts.cs`, `ImportSettings.cs`, `ImportUploadLimits.cs` |

---

## 8. Aplikacja — translations (zapis / approve / odczyty)

| # | Invariant | Reguła | Błąd / uwaga |
|---|-----------|--------|--------------|
| INV-8.1 | 🔵 Zapis: `Id` ≠ `Empty`, `TranslatedText` niepuste i ≤ **32767** znaków | Walidator komendy; limit to `DatFormatConstants.MaxTranslatedTextLength`, granica formatu DAT (ADR-0043). Za nim stoją guard domenowy (INV-1.7) i `CHECK` w bazie. Walidator liczy tekst w postaci wysłanej, przed usunięciem końcowych nowych linii (INV-1.7), bo nie zna angielskiego; tekst z samych nowych linii jest pusty. | `SaveTranslatedText.cs`, `TranslationConfiguration.cs` |
| INV-8.1a | 🔵 Zapis: polski tekst ma **tyle samo** znaczników `<--DO_NOT_TOUCH!-->` co **obecny** angielski (nigdy `PreviousSourceText`) | Handler sprawdza to przez `TranslationSource.CheckPlaceholderCountOf`, bo walidator nie zna angielskiego. Sprawdzenie stoi przed limitem zapisów, którego zezwolenie zapisuje się samo, więc odmowa nic nie zmienia i nic nie zużywa. Import może potem zmienić liczbę w angielskim; wtedy odmawia zatwierdzenie (INV-1.14). Patcher pomija i zgłasza wiersz, którego liczba kawałków ≠ liczba argumentów fragmentu + 1 (`Fragment.FitsPieceCount`, ADR-0043). | `TranslationEntity.TranslatedText.PlaceholderCountMismatch` (400, `SaveTranslatedText.cs`) |
| INV-8.1b | 🔵 Zapisany polski nie ma znaków, których gra nie używa: znaków sterujących poza tabulatorem, CR i LF oraz U+2028 i U+2029 | Zapis i kopia do identycznych wierszy usuwają je po cichu (`UnsupportedCharacters.RemoveFrom`) przed walidatorem i przed liczeniem znaczników; znak, który łamie linię, staje się spacją, a U+001E łącznikiem. Za tym stoi guard w `TranslationProposalText.Create`. Patcher pomija i zgłasza wiersz z takim znakiem (`Translation.FindUnsupportedCharacter`, aneks ADR-0043 z 2026-12-13). | `SaveTranslatedText.cs`, `FillIdenticalTranslations.cs`, `TranslationProposalText.cs` |
| INV-8.1c | 🔵 Zapis nazywa tekst, który zastępuje: `If-Match` z `translatedTextETag` wiersza (#1589) | Tag to skrót tekstu, który wiersz pokazuje (oczekująca propozycja, a bez niej tekst w grze), więc zatwierdzenie i import go nie zmieniają. Brak czytelnego tagu (także `*`) → 428, tag innego tekstu → 412; każda odmowa to jedna linia logu Information z kontem i wierszem. Tekst, który wiersz już pokazuje, daje 200 z każdym tagiem i niczego nie zapisuje, w każdym statusie. Sprawdzenie stoi po 400, 404 i 422, a przed limitem zapisów, więc odmowa nic nie zmienia i nic nie zużywa. Kopia (INV-8.14) sprawdza tak samo swój wiersz. | `Translations.StaleText` (412), `Translations.TextTagRequired` (428) (`TranslationSaveBudgetGate.CheckShownText`, `TranslatedTextETag.cs`) |
| INV-8.2 | 🔵 Zapis na nieznanym `id` wiersza → `NotFound` (404) | Wiersz powstaje z importu, nie z zapisu. Adres zapisu to adres tekstu wiersza, `PUT /api/v1/translations/{id}/translated-text` (#1588). | `TranslationEntity.NotFound(id)` (`SaveTranslatedText.cs`) |
| INV-8.3 | 🔵 Zapis na miękko usuniętym albo na wierszu „Nie do tłumaczenia” → 422 | Oba są poza pracą. Rozstrzyga status wiersza, nie jego angielski, więc wiersz z polskim dalej przyjmuje zapis (#1421). Odmowa przychodzi przed limitem zapisów. | `TranslationEntity.CannotEditRemoved`, `TranslationEntity.CannotEditNothingToTranslate` (`Translation.CheckCanPropose`) |
| INV-8.4 | 🔵 Zapis tworzy profil autora **przed** stemplowaniem FK | Prowizjonowanie w handlerze (middleware z INV-4.4 nie daje gwarancji). | `SaveTranslatedText.cs` |
| INV-8.5 | 🔵 Zapis **nigdy** nie planuje przebudowy artefaktu (#1384) | Zapis dodaje oczekującą propozycję i nie zmienia tekstu w grze, więc plik zostaje bajt w bajt taki sam. Zapis planuje tylko nowe liczenie liczb strony głównej (INV-8.13), przez `IPublicProgressRefreshScheduler`, który przebudowy zaplanować nie umie. | `SaveTranslatedText.cs` |
| INV-8.6 | 🔵 Approve: ciało `{ proposalId, updatedAt }`; `Id`/`ProposalId` ≠ `Empty` (walidator); nieznany → 404; tworzy profil recenzenta; po sukcesie planuje przebudowę | Zła liczba znaczników → 400 bez zapisu i bez przebudowy (INV-1.14). Wczytany wiersz ma tylko oczekującą propozycję i tę w grze, więc każdą inną wskazaną propozycję handler czyta osobno, bez śledzenia, i przekazuje do `Approve` (#50, ADR-0078). Po `Approve` wiersz wraca do zbioru dystrybucji, więc artefakt jest przebudowywany w tle. Powtórka (INV-1.11) → 204 bez zapisu; przebudowa jest planowana jeszcze raz, bo proces pierwszej próby mógł się zatrzymać przed nią. | `ApproveTranslation.cs` |
| INV-8.7 | 🔵 Listę widzą tylko **zalogowani**, a lista nie przyjmuje języka | Decyzja właściciela z 2026-12-29 (#1955): teksty należą do twórcy gry. Brak tokena albo odrzucony (np. wygasły) token daje 401, a token usługi 403, bez zapytania do bazy. Lista trzyma tylko polskie wiersze; stary parametr `lang` jest ignorowany (#1478). `mine=true` od callera bez profilu tłumacza daje pustą stronę (#1491). | `ListTranslations.cs` |
| INV-8.8 | 🔵 Lista **pomija** miękko usunięte, a wiersze `NothingToTranslate` pokazuje tylko z `status=NothingToTranslate`, także przy wyszukiwaniu (#1421); domyślny sort `(FileId, GossipId)`, a z `mine=true` `(WrittenAt pokazanej propozycji malejąco, FileId, GossipId)` + opcjonalny `?sort=` z białej listy; `pageSize` w zakresie 1–100 | `RemovedInVersion == null`; `Page` ≥ 1, `PageSize` przycięty do 1–100. `sort` (`fileId`/`gossipId`/`status`/`submittedAt`, `:asc`/`:desc`) zawsze zawiera unikalny klucz, więc porządek jest pełny; każda kolumna sortuje raz, nieznany klucz daje sort po `FileId`, a `sort` bez żadnego klucza (`,`) liczy się jak brak sortu. Jawny `sort` zawsze wygrywa. `mine=true` zostawia wiersze, których pokazaną propozycję (oczekującą, a bez niej odesłaną, a bez niej tę w grze; #1345) napisał tłumacz callera z tokenu; caller bez profilu dostaje pustą stronę (#1491, #1384). „Najnowsze” to czas napisania tekstu (`WrittenAt`): kopia z zatwierdzenia zachowuje czas tekstu, który kopiuje, więc zatwierdzenie nie przesuwa wiersza, a odesłanie też nie. `changeWaiting=true` zostawia wiersze `Approved` z nowszą oczekującą propozycją, a `rejected=true` wiersze, których ostatni tekst odesłano, z tekstem w grze albo bez (#1345). Każdy wiersz obu domyślnych porządków dostaje nieprzezroczyste `place`, a `after=<place>` zwraca wiersze po nim, z numerem strony pierwszego z nich (ADR-0077, #1490). Sortowanie, filtr „po miejscu” (z niego handler liczy też stronę) i miejsce pochodzą z jednej klasy `TranslationListOrder`, więc nie mogą się rozjechać. `after` z `sort`, nieczytelne miejsce albo miejsce drugiego porządku → 400, nigdy 500. | `ListTranslations.cs`, `TranslationListOrder.cs`; limity strony: `ListTranslationsRequest.cs` (Contracts) |
| INV-8.9 | 🔵 ⚠️ Każdy znak wyszukiwanego słowa pasuje tylko do siebie, w każdym trybie `match` (#1477); liczba szuka też po id | `Contains`: ILIKE z escape `\`, więc dosłowne `%`/`_` w tekście LOTRO pasują tylko do siebie. `WholeWord` i `WholeText`: regex PostgreSQL (`~*`), w którym każdy znak ASCII poza literą i cyfrą dostaje `\`; znaki spoza ASCII zostają bez zmian, bo `\` w środku emoji psuje tekst. Tryb spoza trzech wartości (`match=7`) → 400 `Translations.UnknownSearchMatch`. Fraza z samych cyfr 0–9 dodaje wiersze, których `FileId` lub `GossipId` jest jej równy, a `FileId:GossipId` dodaje ten jeden wiersz (#1406), w każdym trybie `match`. Dopasowanie po id tylko dodaje wiersze, nigdy nie ukrywa trafień w tekście; usunięte wiersze dalej są pominięte. | `ListTranslations.cs`, `TranslationSearchTermParser.cs` |
| INV-8.10 | 🔵 Get-one: id `Empty` → `NotFound` (bez zapytania do bazy) | Same zera nigdy nie wskazują wiersza. | `GetTranslation.cs` |
| INV-8.11 | 🔵 Stats liczy aktywny katalog bez wierszy `NothingToTranslate`; `Translated` = Draft + Approved + NeedsReview | Wiersze `NothingToTranslate` mają własny licznik i nie wchodzą do żadnego innego (#1421). Jedno grupowane zapytanie; `Remaining = Total - Approved`; wynik w cache serwera na **30 s** (`HybridCache`, AUDIT-EF-04). | `GetTranslationStats.cs` |
| INV-8.12 | 🔵 Bulk approve (#322): 1–100 pozycji `{ id, proposalId, updatedAt }`, liczy się pierwsza pozycja wiersza; zatwierdza, co się da | Każdą pozycję rozstrzyga `Approve` (INV-1.11), ale bez przywracania: starsza zatwierdzona wersja jest pomijana (#50). Wiersz zmieniony, propozycja nieaktualna, wiersz usunięty, zła liczba znaczników (INV-1.14) i powtórka liczą się jako skipped, **bez** 400/404/409/422 dla pojedynczego wiersza; `Approved + Skipped == Requested`. Jeden `SaveChanges`: inny zapis, który po odczycie zmieni wiersz zatwierdzany w tej partii, daje 409 `Db.ConcurrencyConflict` dla całej partii (ADR-0078 §6); wiersza pominiętego partia nie zapisuje, więc zapis w nim jej nie psuje; przebudowa jest planowana, gdy coś zatwierdzono albo gdy była powtórka. Profil recenzenta powstaje przed partią — błąd przerywa całość. | `BulkApproveTranslations.cs` |
| INV-8.13 | 🔵 Publiczny podgląd postępu (`GET /progress`, #309) | Anonimowy; te same grupy co stats, więc też bez wierszy `NothingToTranslate` (#1421), + wersja **Processed** z najwyższym numerem (`null` przed pierwszym importem); tylko sumy. API trzyma wynik w pamięci bez limitu czasu, więc odwiedzający bez konta nie wysyła zapytania do bazy (#1954); wyjątek to chwila po starcie, zanim skończy się pierwsze liczenie. Liczy go od nowa w tle, najwyżej raz na okno debounce, po każdym zapisie, który zmienia którąś z liczb: zapis tłumaczenia, kopia do identycznych, approve, bulk approve, odesłanie tekstów, import, poprawiony numer wersji; także po starcie, gdy plik dla graczy jest już zapisany. Nieudane liczenie zostawia ostatnie dobre liczby, jest planowane od nowa i nie powtarza przebudowy pliku. | `PublicProgressSnapshot.cs`, `TranslationFileRebuildWorker.cs` |
| INV-8.14 | 🔵 Kopia do identycznych wierszy (`POST /translations/{id}/fill-identical`, #1587) zapisuje tekst tylko w **żywych wierszach bez zatwierdzonego tłumaczenia** (pustych i wersjach roboczych, dowolnego autora, #1648) o tym samym `SourceText`, `ArgsOrder` i `ArgsId`, oraz w tym wierszu, gdy jego tekst się zmienił | Wiersze do wypełnienia serwer znajduje w chwili zapisu; klient nigdy nie wysyła listy. Wiersz zatwierdzony (też z czekającą poprawką), wiersz w „Do ponownego sprawdzenia”, wiersz usunięty i wiersz „Nie do tłumaczenia” (#1421) nigdy się nie zmieniają. Wersja robocza, która ma już dokładnie ten tekst, jest pomijana; zastąpiona zostaje w historii propozycji. Długość i liczba znaczników są sprawdzane raz, na wpisanym tekście. Każdy zapis to oczekująca propozycja; kopia ma pochodzenie „kopia identycznego tekstu” i link do propozycji, którą kopiuje (#1384). Tekst porównuje się z tekstem, który pokazywał formularz (oczekująca propozycja, a bez niej tekst w grze), więc niezmieniony tekst nic nie dodaje w tym wierszu. Gdy ktoś zapisał ten wiersz po wczytaniu strony, cała kopia jest odrzucona (412, INV-8.1c). Kopia nigdy nie planuje przebudowy. Jedna transakcja: 409 na jednym wierszu i żaden się nie zmienia. | `FillIdenticalTranslations.cs`, spec 0019 |
| INV-8.15 | 🔵 Kopia: zwykły tłumacz zużywa jedno zezwolenie na każdy zapisany wiersz, wszystko albo nic | Zezwolenia (N, plus jedno, gdy ten wiersz się zmienia) wchodzą jednym `INSERT` przed zmianą tekstu; nadpisaniem jest zezwolenie każdej zastąpionej wersji roboczej oraz tego wiersza, gdy miał polski tekst (poprawka ADR-0072 z 2026-12-24). Kopię, która nie zmieści się w limicie zapisów albo nadpisań, odrzucają dwa zliczenia (wierszy do wypełnienia i okna konta), zanim wczyta się jakikolwiek wiersz i zapisze zezwolenie. Odmowa (429 z kodem limitu) i każdy błąd przed commitem oddają wszystkie zezwolenia (poprawka ADR-0072 z 2026-11-27); utraconą odpowiedź commitu sprawdza istnienie pierwszej nowej propozycji (#1384). Admin i Recenzent nie mają limitu. Strona nigdy nie ponawia kopii. | `TranslationSaveBudgetGate.cs`, `FillIdenticalTranslations.cs` |
| INV-8.16 | 🔵 Panel identycznych wierszy liczy `fillableIdenticalCount` i daje link `fill-identical` tylko przy liczniku ≥ 1 | Licznik obejmuje wszystkie żywe wiersze bez zatwierdzonego tłumaczenia (puste i wersje robocze, też te, które mają już tekst tego wiersza) z tym samym tekstem i args, nie tylko 50 pokazanych, bez wierszy „Nie do tłumaczenia”, których nie ma też w panelu (#1421). `fillableWithOtherTextCount` liczy te z nich, które mają inny tekst niż formularz tego wiersza; przy 0 kopia tekstu tego wiersza niczego by nie zapisała. `ILinkFactory` odtwarza politykę endpointu (ADR-0040 i jego poprawka z 2026-11-27). | `ListSameSourceTextTranslations.cs`, `TranslationAggregateLinkFactory.cs` |
| INV-8.17 | 🔵 Historia wiersza (`GET /translations/{id}/history`, #50): **każda** propozycja wiersza, od najnowszej, stronami; czyta ją każdy zalogowany tłumacz | Także wiersz usunięty i „Nie do tłumaczenia”, i oba dostają link `history`. Porządek `(CreatedAt, Id)` malejąco jest pełny, więc strony nie gubią i nie powtarzają wpisów. Strona ma domyślnie 20 wpisów, a `pageSize` mieści się w 1–100; strona za ostatnią daje pustą listę i prawdziwe `totalCount`. `kind` to zwykły tekst, nigdy enum, bo strona odrzuciłaby całą odpowiedź na nieznanej nazwie (spec 0014). Link `approve` na starszej zatwierdzonej wersji to przywrócenie. Nieznany wiersz → 404. | `ListTranslationHistory.cs`; limity strony: `ListTranslationHistoryRequest.cs` (Contracts) |
| INV-8.18 | 🔵 Odesłanie (`POST /translations/{id}/reject`, #1345): ciało `{ proposalId, reason }`; tylko `Admin` do #1368 | Każde odesłanie rozstrzyga `Reject` (INV-1.15). Nie planuje przebudowy pliku, bo tekst w grze się nie zmienia; planuje nowe liczenie liczb strony głównej (INV-8.13), także przy powtórce, bo proces pierwszej próby mógł się zatrzymać przed nim. Wskazaną propozycję, która nie czeka, handler czyta osobno, bez śledzenia. Link `reject` stoi na oczekującej propozycji i nigdy nie dostaje go jej autor. | `RejectTranslationProposal.cs`, `TranslationAggregateLinkFactory.cs` |
| INV-8.19 | 🔵 Zbiorcze odesłanie (`POST /translations/reject`, #1345): 1–100 pozycji `{ translationId, proposalId, reason }`, każda ze swoim powodem; liczy się pierwsza pozycja wiersza | Jeden pusty albo za długi powód odrzuca całe żądanie (400), zanim cokolwiek się wczyta. Pozycja, której `Reject` by nie przyjął, jest pomijana i policzona, powtórka też; własne teksty liczy osobno `skippedOwn`. `Rejected + Skipped == Requested`. Jedna transakcja: inny zapis wiersza z partii po jej odczycie → 409 `Db.ConcurrencyConflict` i nic nie wraca. | `BulkRejectTranslationProposals.cs` |

---

## 9. Aplikacja — game versions

| # | Invariant | Reguła | Błąd / uwaga |
|---|-----------|--------|--------------|
| INV-9.1 | 🔵 Register: `Version` niepuste, ≤ **11** znaków | Walidator komendy. | `RegisterGameVersion.cs` |
| INV-9.2 | 🔵 Powtórzona wersja (po formie kanonicznej) albo nie wyższa od zarejestrowanych → 422 | Handler wczytuje cały rejestr (`GetAllAsync`) i oddaje go `GameVersion.Create`, które pilnuje obu reguł (INV-3.9). | `GameVersionEntity.LotroNotationVersion.AlreadyTaken` / `GameVersionEntity.NotHigherThanEarlierVersions` (`RegisterGameVersion.cs`) |
| INV-9.3 | 🔵 Register zwraca **201** z `Location` na endpoint pozycji | `/api/v1/game-versions/{id}`. | `RegisterGameVersion.cs` |
| INV-9.4 | 🔵 Lista bez stronicowania; domyślnie od najwyższego numeru + opcjonalny `?sort=` | Wierszy jest mało (jeden na update gry), więc numery porównuje kod, w pamięci (ADR-0089). Klucze `version`/`detectedAt`/`status` (sort po **tekście**, nie po wartości liczbowej); nieznany klucz daje sort po `DetectedAt`, **rosnąco**, o ile nie ma `:desc` (od najstarszej, odwrotnie niż domyślny porządek). `sort` bez żadnego klucza (`,`) liczy się jak brak sortu. | `ListGameVersions.cs` |
| INV-9.5 | 🔵 Get-one: id `Empty` → `NotFound` | Bez zapytania do bazy. | `GetGameVersion.cs` |
| INV-9.6 | 🔵 Delete (#209, admin): każda wersja **poza** `Processed`, **i** bez referencji | Guard domenowy `EnsureCanBeDeleted` (INV-3.7) + sprawdzenie `AnyReferencesGameVersionAsync` w handlerze → 422; nieznany id → 404; sukces → **204**. Admin dostaje link `delete` na wersji innej niż `Processed` (#624). Duplikat przy `POST` nadal ignoruje status: błędną rejestrację naprawia się poprawieniem numeru (INV-9.7) albo usunięciem wiersza, nie drugim wierszem z tym samym numerem. Zwolniony numer da się zarejestrować tylko wtedy, gdy jest wyższy od pozostałych (INV-3.9). | `GameVersionEntity.CannotDeleteReferencedVersion` (`DeleteGameVersion.cs`) |
| INV-9.7 | 🔵 Poprawienie numeru (#722, admin): `PUT /game-versions/{id}/version`, każdy status | Walidator jak w INV-9.1 + id; reguły z INV-3.10 → 422; nieznany id → 404; równoległe usunięcie → 409; sukces → **200** z wersją. Link `renumber` ma każda wersja (ADR-0040). Tłumaczenia wskazują wersję po id, więc żaden inny wiersz się nie zmienia. Każdy sukces (też ten sam numer) planuje nowe liczenie liczb strony głównej, więc pokazuje ona nowy numer (INV-8.13); pliku nie przebudowuje. | `RenumberGameVersion.cs` |

---

## 10. Aplikacja — dystrybucja pliku

`GET /api/v1/translation-files/{lang}` — **anonimowy** (pobiera go CLI i aplikacja gracza).

| # | Invariant | Reguła | Błąd / uwaga |
|---|-----------|--------|--------------|
| INV-10.1 | 🔵 `lang` musi być `polish` | Inaczej walidacja w handlerze. | `TranslationFiles.UnsupportedLanguage` (400) (`GetTranslationFile.cs`) |
| INV-10.2 | 🔵 Brak zbudowanego artefaktu → 404 | Plik nigdy nie jest budowany na żądanie (przebudowa w tle — INV-5.3). Pełne pobranie strumieniuje kopię z dysku API, zapisaną raz na hash treści (ADR-0064). | `TranslationFiles.NotFound` (`GetTranslationFile.cs`) |
| INV-10.3 | 🔵 ETag = hash treści; `If-None-Match` → **304** | Silny tag; `*` albo dopasowanie ⇒ 304. Decyzja wymaga tylko hasha, a API trzyma go w pamięci, więc 304 nie budzi bazy (#1941, ADR-0064). Bazę o sam hash, bez wielomegabajtowej treści (PERF-01, #286), pyta tylko wtedy, gdy nic jeszcze nie trzyma: tuż po starcie albo gdy pliku nie ma. `Cache-Control: private, no-cache`. | `GetTranslationFile.cs` |
| INV-10.4 | 🔵 ⚠️ ETag = hash integralności (AUDIT-SEC-01, #391) | Hex SHA-256 treści w UTF-8; patcher liczy hash pobranego pliku i odrzuca go przy niezgodności. Algorytm i format silnego ETagu to kontrakt między kontekstami — zmiana tylko razem z patcherem. | `GetTranslationFile.cs` |

---

## 11. AuthSystem — uwierzytelnianie

Własny serwer OpenIddict + ASP.NET Identity. Opis całości: [auth-tutorial.md](auth-tutorial.md).

| # | Invariant | Reguła | Lokalizacja |
|---|-----------|--------|-------------|
| INV-11.1 | 🔵 Hasło: **8–128** znaków, co najmniej jedna cyfra, mała litera, wielka litera i znak specjalny; nie może być z wycieku | FluentValidation w handlerach API; Identity `RequiredLength=8` + `PasswordMaxLengthValidator` (≤128), więc limit działa też na stronie resetu hasła, która woła Identity bezpośrednio (#1046). Obie warstwy czytają `PasswordConstants`. `BreachedPasswordValidator` odrzuca hasło znane z wycieków przy każdym ustawianiu hasła; gdy sprawdzenie nie może się wykonać, hasło przechodzi (ADR-0066). | `PasswordConstants.cs`, `PasswordValidationRules.cs`, `PasswordMaxLengthValidator.cs`, `BreachedPasswordValidator.cs`, `PersistenceDependencyInjection.cs` |
| INV-11.2 | 🔵 **E-mail jest loginem** (ADR-0022): unikalny bez względu na wielkość liter, ≤ 250, regex; Username = **nazwa tylko do wyświetlania**: unikalna (bez względu na wielkość liter), `\A[a-zA-Z0-9]+\z`, ≤ 150 | Walidator rejestracji + `UsernameConstants`/`EmailConstants` + Identity `AllowedUserNameCharacters`. Unikalność e-maila trzyma **unikalny `EmailIndex`** na `NormalizedEmail`. | `RegisterUser.cs`, `UsernameConstants.cs`, `EmailConstants.cs`, `PersistenceDependencyInjection.cs`, `ApplicationUserConfiguration.cs` |
| INV-11.3 | 🔵 Akceptacja polityki prywatności i **regulaminu** (LEGAL-03) **musi być true**; zgody na przetwarzanie danych **nie ma** (#1073) | Inaczej walidacja rejestracji odrzuca. Obie akceptacje i ich daty są zapisywane i widoczne w eksporcie danych. Konto działa na podstawie umowy (art. 6 ust. 1 lit. b RODO), więc rejestracja nie pyta o zgodę (ADR-0068). Kolumny `DataProcessingConsentGiven` i `DataProcessingConsentDate` zostają tylko dla starszych kont, do usunięcia w kroku expand/contract (ADR-0023, #1130). | `RegisterUser.cs` |
| INV-11.4 | 🔵 ⚠️ Nowy użytkownik dostaje rolę **`Translator`**; ról są trzy: `Admin`, `Translator`, `Reviewer` (#1488) | Rejestracja → `Translator`; seedowany admin → `Admin`. `Reviewer` (Recenzent) nadaje i odbiera tylko admin na stronie „Konta i role”, zawsze obok `Translator`. Na razie zdejmuje tylko limity: 300 zapytań na minutę liczonych na konto i brak dziennego limitu zapisów (ADR-0054, ADR-0072). Zatwierdzać nie może aż do #1368. Każda zmiana roli kończy sesje tej osoby; odświeżenie tokenu z innym zestawem ról jest odrzucane (aneks ADR-0049). | `RegisterUser.cs`, `DatabaseSeederExtensions.cs`, `GrantReviewerRole.cs`, `RemoveReviewerRole.cs`, `TokenEndpoint.cs` |
| INV-11.5 | 🔵 Potwierdzony e-mail **wymagany do logowania**; lockout **5 prób / 5 min** | `SignIn.RequireConfirmedEmail`, `Lockout.MaxFailedAccessAttempts=5`. Udany reset hasła zdejmuje tę blokadę i zeruje licznik błędnych haseł (#1661, aneks ADR-0053). Konto z zaplanowanym usunięciem nie liczy błędnych haseł — blokadę trzyma okno usunięcia (INV-11.9, #861). Zgadywanie hasła takiego konta hamuje osobny budżet na konto: **10 prób / 15 min**; po jego wyczerpaniu nawet poprawne hasło dostaje ogólny komunikat (#881, aneks ADR-0053). | `PersistenceDependencyInjection.cs`, `Login.cshtml.cs`, `AccountBudgets.cs`, `ApplicationUser.cs`, `ResetPassword.cs`, `ResetPassword.cshtml.cs` |
| INV-11.6 | 🔵 Tokeny: access **5 min** (ADR-0049), refresh **9 h** od ostatniego użycia (referencyjne, rotowane, przesuwane); link e-mail / reset **24 h** | Refresh tokeny są w bazie, więc można je unieważnić; każde użycie daje nowy token z pełnymi 9 h. 9 h = 8 h bezczynności cookie strony, które niesie token, plus zapas (#1014). | `OpenIddictSettings.cs`, `OpenIddictExtensions.cs`, `AuthenticationDependencyInjectionExtensions.cs` (Frontend), `PersistenceDependencyInjection.cs` |
| INV-11.7 | 🔵 Odpowiedź nie zdradza, czy adres ma konto | Forgot/Resend zawsze kończą się sukcesem. Token endpoint i strona logowania liczą hash na niby, gdy nie ma użytkownika (także przy lockoucie, a strona logowania także przy wyczerpanym budżecie konta z zaplanowanym usunięciem — #881). Sprawdzenie potwierdzenia e-maila jest **po** weryfikacji hasła. Anonimowe odpowiedzi, które ukrywają istnienie konta, czekają do minimalnego czasu (`IResponseTimeFloor`, ADR-0059). | `TokenEndpoint.cs`, `Login.cshtml.cs`, `ResponseTimeFloors.cs` |
| INV-11.8 | 🔵 ⚠️ **Brak sagi rejestracji** | Rejestracja tworzy tylko użytkownika Auth; profil `Translator` powstaje leniwie przy pierwszym uwierzytelnionym żądaniu do TMS (ADR-0002 §7, ADR-0004 z aneksem). | `RegisterUser.cs` |
| INV-11.9 | 🔵 `DeleteAccount` **planuje** usunięcie RODO — **14 dni na anulowanie** (ADR-0031 / LEGAL-01) | Wymaga hasła. Nic nie jest kasowane od razu: `DeletionScheduledAt` = teraz, `LockoutEnd` = koniec okna (błędne hasła go nie skracają — #861), nowy security stamp i unieważnienie tokenów OpenIddict. Mail z jednorazowym linkiem anulowania idzie przez outbox, zapisany w tej samej transakcji (ADR-0038). Usunięcie wykonuje finalizer **po** oknie i powiadamia TMS (ADR-0065). Anulowanie zdejmuje lockout i **wymusza reset hasła**; reset hasła w trakcie okna jest zablokowany (konto przywraca tylko link z maila). | `DeleteAccount.cs`, `CancelAccountDeletion.cs`, `AccountDeletionFinalizer.cs`, `ResetPassword.cs`, `GdprSettings.cs` |
| INV-11.10 | 🔵 Auth code + **PKCE**, a Frontend jest klientem poufnym z sekretem (`lotrokoniecdev-frontend`, ADR-0074); poza Development/Testing klucze RSA-2048 / AES-256 i oba sekrety klientów są sprawdzane przy starcie | Development i Testing używają kluczy jednorazowych; password flow jest włączony tylko w `Testing`. | `OpenIddictExtensions.cs` |
| INV-11.11 | 🔵 **Logowanie = e-mail + hasło** na każdej ścieżce | Strona logowania i password grant używają `FindByEmailAsync`; username **nigdy nie loguje** (username nie może zawierać `@`). Claim `name` = username (ADR-0022). | `Login.cshtml.cs`, `TokenEndpoint.cs` |
| INV-11.12 | 🔵 Z „Zapamiętaj mnie” logowanie trwa **30 dni od ostatniego użycia**, bez tego kończy się z przeglądarką lub po **30 minutach** (ADR-0087) | Długa sesja jest tylko na serwerze logowania (wiersz w bazie, ADR-0062). Strona prosi o nią po cichu (`prompt=none`) i tylko w przeglądarce, która ma cookie `.lotrokoniecdev.remembered-sign-in`. Wylogowanie i zmiana hasła kończą ją od razu. Pole „Zapamiętaj mnie” nie jest zaznaczone domyślnie. | `Program.cs` i `AuthorizeEndpoint.cs` (AuthSystem.API), `SilentSignInMiddleware.cs`, `RememberedSignInCookie.cs` |

---

## 12. Rozbieżności i rzeczy warte uwagi

Krótka lista miejsc oznaczonych ⚠️; szczegóły są w podanym wierszu.

- `PreviousSourceText` jest zamrożony na kolejne zmiany źródła (INV-1.4).
- `GossipId == 0` jest legalny (INV-2.1).
- Sama zmiana argumentów to zmiana źródła (INV-2.2).
- Forma kanoniczna wersji: `48` i `48.0` to ta sama wersja, więc kolidują przy rejestracji (INV-3.5, INV-9.2).
- Porządek wersji to numer, nie data rejestracji (INV-3.4, ADR-0089) — DAT vnum nie nadaje się na wersję treści (knowledge base).
- Długość i liczba członów wersji są liczone na surowym wejściu (INV-3.6, INV-3.8).
- Import nie widzi echa naszego polskiego jako zmiany (INV-6.5).
- Usunięcie ponad 20% aktywnych wierszy wymaga `allowMassRemoval=true` (INV-7.6, spec 0001 Q4).
- Przebudowa artefaktu jest asynchroniczna (INV-5.3, ADR-0021); stats ma dodatkowo cache 30 s (INV-8.11), a progress i postęp wpisów katalogu do filtra, strony startowej i „Panelu” liczy ten sam worker, kilka sekund po zapisie (INV-8.13, INV-13.16).
- Teksty gry widzą tylko zalogowani: lista tłumaczeń i katalog wymagają logowania. Publiczny jest plik dla graczy z zatwierdzonym polskim tekstem i `GET /progress` (INV-0.6, INV-8.7, INV-13.18).
- Odpowiedź API tłumaczeń dla callera bez użytkownika nie zawiera nazwy ani id osoby (INV-0.7).
- Wyszukiwarka listy traktuje frazę z samych cyfr także jako `FileId`/`GossipId`, a `FileId:GossipId` jako jeden wiersz; trafienia w tekście zostają (INV-8.9).
- Bulk approve pomija wiersze, których nie da się zatwierdzić, zamiast zwracać 400/404/409/422 (INV-8.12).
- Nowy użytkownik dostaje rolę `Translator`; ról są trzy: `Admin`, `Translator` i `Reviewer`, a `Reviewer` nie może zatwierdzać aż do #1368 (INV-11.4).
- Rejestracja nie tworzy profilu `Translator` (INV-11.8).
- Postęp wpisu katalogu liczy teksty wpisu, więc wiersz użyty w nim dwa razy liczy się dwa razy (INV-13.9). Liczą się też teksty, których LOTRO Companion nie wymienia (INV-13.12).
- Filtr `progress` listy wpisów liczy tylko zatwierdzone teksty: `Untouched` obejmuje też wpis, w którym czekają same szkice (INV-13.16).
- DID z gry nie jest unikalny: każdy ptak i każdy przedmiot zużywalny z danych LOTRO Companion jest też przedmiotem o tym samym DID. Wpis katalogu wskazuje para rodzaj + DID ([sekcja 13](#13-katalog-treści-gry)).

---

## 13. Katalog treści gry

Dwa agregaty (ADR-0086, spec 0008): `CatalogEntry` ze swoimi tekstami i `CompanionDataset`, czyli zapis jednego
importu. Dziś są one, tabele, import pliku zip z `quests.xml` i `deeds.xml` razem z listami kategorii (#366, parser w
`API/Parsing/Companion/`), strona do wysyłania tego pliku (#1952), odczyt jednego wpisu (#368) oraz lista wpisów z ich
kategoriami (#367); pozostałe odczyty dojdą w kolejnych ticketach epika #362.

| Value Object | Reguła | Dokładna wartość | Błąd |
|--------------|--------|------------------|------|
| **CatalogEntryDid** | id z gry w przyjętym zakresie; ⚠️ sam nie jest unikalny, wpis wskazuje dopiero para rodzaj + DID | od `1879048192` (`0x70000000`) do `2147483647` (`int.MaxValue`) | `CatalogEntry.Did.OutsideAllowedRange` (`CatalogEntryDid.cs`) |
| **CatalogEntryName** | niepusta, w jednej linii | ≤ **256** znaków | `CatalogEntry.Name.NullOrEmpty` / `.LongerThanAllowed` (`CatalogEntryName.cs`) |
| **CatalogEntryCategory** | niepusta, w jednej linii; brak kategorii to `null` na wpisie | ≤ **100** znaków | `CatalogEntry.Category.Blank` / `.LongerThanAllowed` (`CatalogEntryCategory.cs`) |
| **CatalogTextRole** | niepusta | ≤ **50** znaków po trim | `CatalogTextSlot.Role.NullOrEmpty` / `.LongerThanAllowed` (`CatalogTextRole.cs`) |
| **CompanionDatasetLabel** | niepusta | ≤ **100** znaków po trim | `CompanionDataset.Label.NullOrEmpty` / `.LongerThanAllowed` (`CompanionDatasetLabel.cs`) |
| **CompanionKindCounts** | liczby importu dla jednego rodzaju nie mogą sobie przeczyć | wpisy ≥ 1, teksty ≥ wpisy, `0` ≤ znalezione ≤ teksty; brakujące są wyliczane | wyjątek (programista) (`CompanionKindCounts.cs`) |

Rodzaj wpisu to nie obiekt wartości, tylko enum `CatalogKind`. Baza trzyma jego nazwę jako tekst, a odczyty stron i
API zostają przy tekście (ADR-0086 §7). `Unset` i wartość spoza listy rzucają wyjątek.

| # | Invariant | Reguła | Lokalizacja / błąd |
|---|-----------|--------|--------------------|
| INV-13.1 | 🟢 Wpis ma co najmniej **jeden** tekst | Rekord bez tekstów mapper pomija przed `Create`. | `CatalogEntry.TextSlots.Empty` (`CatalogEntry.cs`) |
| INV-13.2 | 🟢 Kolejność tekstów się nie powtarza | Nadaje ją sam wpis: to miejsce na liście, od 0. `TextSlots` zwraca teksty w tej kolejności także po wczytaniu z bazy. Indeks unikalny (wpis + `SortOrder`) to druga linia. | `CatalogEntry.cs`, `CatalogTextSlotConfiguration.cs` |
| INV-13.3 | 🟢 Wpis zawsze ma nazwę | Rekord bez nazwy dostaje nazwę zastępczą albo odpada przed `Create` (ADR-0086 §8). | `CatalogEntryName.cs` |
| INV-13.4 | 🟢 ⚠️ Teksty są czyszczone, nie odrzucane | Znaki, których gra nie używa, znikają z każdego tekstu, ale znak, który łamie linię, staje się spacją, a U+001E łącznikiem (`UnsupportedCharacters`, jak w INV-8.1b). Nazwa i kategoria z nową linią trafiają do jednej linii. | cztery tekstowe VO wyżej |
| INV-13.5 | 🟢 Zapis importu ma co najmniej jeden rodzaj, a rodzaj występuje **raz** | Po `Create` listy nie da się zmienić. Inaczej wyjątek. | `CompanionDataset.cs` |
| INV-13.6 | 🔵 Unikalna para DID + rodzaj | Pilnuje jej indeks w bazie, bo dotyczy wielu wpisów naraz. | `CatalogEntryConfiguration.cs` |
| INV-13.7 | 🔵 Wpis wskazuje rodzaj i DID, nigdy nasze id | Rodzaj z adresu pasuje bez względu na wielkość liter, a odpowiedź podaje zapisaną pisownię. Rodzaj zostaje tekstem, więc działa też taki, którego to wydanie nie zna. | `CatalogEntry.NotFound` (`GetCatalogEntry.cs`) |
| INV-13.8 | 🔵 Wpis, jego wymienione teksty i ich wiersze to **jedno** zapytanie | Nasze id wpisów zmieniają się przy każdym imporcie, więc import między dwoma zapytaniami dałby wpis bez tekstów. Pozostałe teksty z pliku wpisu to drugie zapytanie, które szuka po rodzaju i DID, więc import ich nie ukryje. | `GetCatalogEntry.cs` |
| INV-13.9 | 🔵 ⚠️ Postęp wpisu liczy **teksty wpisu**, nie wiersze | Wiersz użyty w dwóch miejscach liczy się dwa razy. Tekst bez żywego wiersza jest tylko w `missingSlots`, a wiersz „Nie do tłumaczenia” (#1421) w żadnym liczniku, więc `totalSlots` może być 0. Tekst o roli `Other` liczy się jak każdy inny i nigdy nie jest w `missingSlots`. Regułę mają dwie kopie, w C# dla jednego wpisu i w SQL dla listy, a test porównuje ich liczby. | `CatalogEntryProgress.cs` |
| INV-13.10 | 🔵 Każda odpowiedź ze szczegółami tłumaczenia ma prawdziwą listę `memberships` | Pusta lista znaczy, że żaden wpis nie wymienia tekstu ani nie ma go, jako żywego, w swoim pliku. Odczyt, zapis i kopia do identycznych wierszy czytają szczegóły jednym kodem, bo jego projekcja jest prywatna. | `TranslationDetailReader.cs` |
| INV-13.11 | 🔵 Nazwa kategorii pochodzi tylko z listy **swojego** rodzaju | Questy i deedy używają tych samych numerów do różnych kategorii: 9 to „Hoarhallow” albo „Class”. Lista niesie swoją nazwę, a parser bierze tę, którą podaje rodzaj. Zip bez listy rodzaju, który przynosi, odpada w całości (422, decyzja właściciela z 2026-12-31, #1974). Kod, któremu lista nie daje nazwy, zostaje numerem. | `CatalogImport.CategoryListMissing` (`CompanionZipReader.cs`), `CompanionFileParser.cs`, `ICompanionRecordMap.cs` |
| INV-13.12 | 🔵 Quest i deed pokazują **wszystkie** żywe teksty ze swojego pliku | Plik wpisu to `FileId` jego tekstu `Name`. Teksty, których wpis nie wymienia (porównanie po obu numerach klucza), stoją na końcu, w kolejności `GossipId`, z rolą `Other`. Nie są zapisane w bazie. Regułę ma jedno wspólne zapytanie, z którego korzysta każdy odczyt tekstów wpisu. Wpis innego rodzaju albo bez tekstu `Name` nie ma takiej grupy. | `CatalogEntryTexts.cs` |
| INV-13.13 | 🔵 Importy katalogu idą **jeden po drugim**, wygrywa ostatni | Import blokuje tabelę `CompanionDatasets` do końca transakcji, więc drugi czeka, a potem podmienia dane pierwszego. Czas importu jest brany po blokadzie, więc najnowszy zapis zawsze opisuje dane, które mamy. | `ImportCatalog.cs`, `CompanionDatasetRepository.cs` |
| INV-13.14 | 🔵 Import podmienia **cały rodzaj albo nic** i nigdy nie podmienia go na pusty | Plik bez ani jednego wpisu odpada (422), zanim cokolwiek zostanie usunięte. Rodzaj, którego nie ma w pliku zip, zostaje. | `CatalogImport.NoEntries` (`CompanionZipReader.cs`) |
| INV-13.15 | 🔵 Import katalogu nie zmienia żadnego tłumaczenia i nie zleca przebudowy pliku dla graczy | Katalog tylko pokazuje wiersze. Liczbę pasujących tekstów czyta, a do `Translations` nic nie pisze. Zleca tylko nowe liczenie postępu wpisów: po commicie, a po błędzie zapisu też, bo commit mógł się udać, a zginęła tylko odpowiedź (#1968). | `ImportCatalog.cs` |
| INV-13.16 | 🔵 ⚠️ Filtr i sortowanie `progress` oraz strona startowa liczą tylko **zatwierdzone** teksty | `Untouched` to zero zatwierdzonych, nawet gdy czekają szkice; `InProgress` to część, `Complete` to wszystkie. Wpis bez tekstu do tłumaczenia nie pasuje do żadnego z trzech i sortuje się jak 0%. Czytają liczby trzymane w pamięci API: worker liczy je od nowa po approve, imporcie tekstów, imporcie katalogu i starcie, nigdy po zapisie (#1968, ADR-0021). Te same liczby, zsumowane po kategorii, pokazuje strona startowa (#1974), a „Panel” sumuje je dalej po przedziale poziomów i grupie (#372). Dlatego filtr, strona startowa i „Panel” mogą być kilka sekund za approve, a pasek wpisu na liście jest zawsze liczony na żywo. | `CatalogEntries.UnknownProgress` (`ListCatalogEntries.cs`), `CatalogProgressSnapshot.cs` |
| INV-13.17 | 🔵 Lista wpisów ma pełną kolejność: kategoria, poziom, nazwa, DID | Klucze z `sort` stają przed nimi. Kod poziomu (poniżej zera) i brak poziomu to jedna grupa **po** prawdziwych poziomach, w obu kierunkach. Tak samo wpis bez kategorii stoi po wszystkich kategoriach. | `CatalogEntryListOrder.cs` |
| INV-13.18 | 🔵 Listę wpisów, kategorie i wpis widzą tylko zalogowani | Decyzja właściciela z 2026-12-29 (#1955). Token usługi nie wystarcza, bo nie wskazuje osoby. | `ListCatalogEntries.cs`, `ListCatalogCategories.cs`, `GetCatalogEntry.cs` |
| INV-13.19 | 🟢 Każda kategoria stoi w **dokładnie jednym** miejscu strony startowej | Decyduje pierwsza pasująca reguła: linia w kodzie, znany początek, tekst przed dwukropkiem, nazwa krainy albo jej części, a na końcu „Pozostałe”. Nazwy questów i deedów są liczone razem, bo miejsce deeda może zależeć od questów. Miejsca nie ma w bazie: wychodzi przy każdym odczycie (ADR-0086, #1974). | `CatalogCategoryPlaces.cs`, `CatalogCategoryLines.cs` |

---

## 14. Glosariusz

Agregat `GlossaryEntry` ze swoją historią (`GlossaryChange`). Zasady: spec 0024, kształt danych: ADR-0090.

| Value Object | Reguła | Dokładna wartość | Błąd |
|--------------|--------|------------------|------|
| **GlossaryEnglishTerm** | niepusty, w jednej linii i znakami gry (`GlossaryTermText.Flatten`), z literą lub cyfrą poza zewnętrznymi `…` | ≤ **100** znaków | `GlossaryEntry.EnglishTerm.NullOrEmpty` / `.LongerThanAllowed` / `.NoLetterOrDigit` |
| **GlossaryPolishTerm** | niepusty, w jednej linii, z literą lub cyfrą | ≤ **100** znaków | `GlossaryEntry.PolishTerm.*`, jak wyżej |
| **GlossaryNote** | w jednej linii; pusta notatka to brak notatki | ≤ **500** znaków | `GlossaryEntry.Note.LongerThanAllowed` |
| **GlossaryOtherPolishForms** | każda forma z literą lub cyfrą; powtórka liczy się raz | ≤ **20** form po ≤ **100** znaków | `GlossaryEntry.OtherPolishForms.TooMany` / `.LongerThanAllowed` / `.NoLetterOrDigit` |

| # | Invariant | Reguła | Lokalizacja / błąd |
|---|-----------|--------|--------------------|
| INV-14.1 | 🟢 Każda zmiana terminu ma swój wpis historii | Dodaje go sam agregat w `Create`, `Change` i `Remove`: autor, czas, tekst przed i po. Wpisu nikt nie zmienia ani nie kasuje. | `GlossaryEntry.cs`, `GlossaryChange.cs` |
| INV-14.2 | 🟢 ⚠️ Ten sam tekst jeszcze raz to sukces bez zapisu, sprawdzany **przed** wersją formularza | Strona ponawia PUT, gdy odpowiedź zginie, a wtedy wersja jest już stara. | `GlossaryEntry.Change` |
| INV-14.3 | 🟢 Zmiana z nieaktualną wersją → 409 | Wersją jest licznik `Version`, nie czas ani skrót tekstu: cofnięta zmiana to też nowa wersja. Dwa zapisy naraz łapie `xmin`, a handler wczytuje wtedy termin jeszcze raz: podwójne kliknięcie to sukces, inny tekst to 409. | `GlossaryEntry.ChangedMeanwhile`, `Db.ConcurrencyConflict` |
| INV-14.4 | 🔵 Para angielski + polski jest jedna wśród nieusuniętych wpisów | Angielski porównywany po `GlossaryTermText.LiteralOf` (bez wielkości liter i zewnętrznych `…`), polski dokładnie. Handler → 422, indeks unikalny przy dwóch zapisach naraz → 409 z tym samym kodem. | `GlossaryEntry.AlreadyExists`, `GlossaryEntryConfiguration.cs` |
| INV-14.5 | 🔵 Wpis historii zawsze wskazuje istniejący termin | Klucz obcy `EntryId` z `Restrict`: baza nie przyjmie wpisu bez terminu i nie pozwoli skasować terminu, który ma historię. | `GlossaryEntryConfiguration.cs`, `GlossaryEntryLoadTests` |
| INV-14.6 | 🔵 Usunięty termin znika z listy, wyszukiwania i edytora, ale nie z historii | Każde zapytanie samo pomija `IsRemoved`. | `ListGlossaryEntries.cs`, `GlossaryTermFinder.cs` |
| INV-14.7 | 🔵 Każda odpowiedź ze szczegółami wiersza niesie terminy z jego angielskiego | Jeden czytnik dla odczytu, zapisu i kopii do identycznych wierszy. | `TranslationDetailReader.cs` |
| INV-14.8 | 🔵 Brak terminu nigdy nie odrzuca zapisu | Strona zatrzymuje zapis raz, „Zapisz mimo to” zapisuje (decyzja właściciela, 2026-12-09). API niczego nie sprawdza. | `GlossaryTermChecker.cs` (Frontend) |
| INV-14.9 | 🔵 Wczytanie pliku to wszystko albo nic | 1–1000 wpisów; para, która już jest, zostaje bez zmian, więc ten sam plik można wysłać dwa razy, także podwójnym kliknięciem: gdy ktoś doda parę w trakcie, handler wczytuje pary jeszcze raz. | `Glossary.InvalidImportEntry` (`ImportGlossaryEntries.cs`) |
