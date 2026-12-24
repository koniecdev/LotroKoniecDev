using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// The privacy policy is legal text, so the owner sets its wording. These lines pin the wording his rulings
/// and reviews settled, so a later edit cannot drop one unnoticed.
/// </summary>
public sealed class PrivacyPolicyPageTests : EndpointsTestBase
{
    private static readonly Uri PrivacyPolicyPage = new("/Account/PrivacyPolicy", UriKind.Relative);

    [Theory]
    [InlineData("hasło zapisane wyłącznie jako jednokierunkowy skrót (hash)")]
    [InlineData("wnieść sprzeciw wobec przetwarzania danych w celu zapewnienia bezpieczeństwa serwisu (art. 21 RODO)")]
    [InlineData("Konto prowadzimy na podstawie umowy, a nie zgody")]
    [InlineData("<strong>Google Ireland Limited (Irlandia)</strong> — skrzynka Gmail")]
    [InlineData("<strong>Cloudflare, Inc.</strong> — przechowywanie zaszyfrowanych kopii zapasowych bazy danych w usłudze R2")]
    [InlineData("<strong>Backblaze, Inc.</strong> — przechowywanie drugiej, niezależnej kopii tych samych zaszyfrowanych kopii zapasowych bazy danych w usłudze B2, w regionie UE")]
    [InlineData("potem obaj dostawcy kopii usuwają ją automatycznie, zwykle w ciągu dwóch kolejnych dób")]
    [InlineData("przechowujemy poza dostawcą bazy przez <strong>30 dni</strong> od jej utworzenia")]
    [InlineData("dane kont usuniętych po jej utworzeniu usuwamy ponownie, zanim wrócą do serwisu")]
    [InlineData("wyłącznie do odtworzenia danych po awarii lub nadużyciu oraz do okresowego sprawdzenia, że da się je odtworzyć")]
    [InlineData("<strong>Cookie informacji o plikach cookie</strong> — zapamiętuje, że w tej przeglądarce wyświetliliśmy już informację o plikach cookie")]
    [InlineData("<strong>Cookie zapamiętanego logowania</strong> — powstaje tylko wtedy, gdy przy logowaniu zaznaczysz „Zapamiętaj mnie na tym urządzeniu”")]
    [InlineData("(<code>.lotrokoniecdev.remembered-sign-in</code>, ważne 30 dni od ostatniego logowania, także automatycznego). Znika, gdy się wylogujesz")]
    [InlineData("oraz aplikacja na komputer <strong>„LOTRO po Polsku”</strong> przetwarzają dane osobowe")]
    [InlineData("Przetwarzamy wyłącznie dane niezbędne do działania serwisu i aplikacji na komputer oraz raporty o błędach i statystyki użycia z tej aplikacji:")]
    [InlineData("<strong>Raporty o błędach aplikacji na komputer</strong> — gdy klikniesz w niej „Wyślij raport”, a po awarii aplikacji także bez kliknięcia, jeśli się na to zgodzisz. Co zawiera raport, opisuje sekcja 09")]
    [InlineData("<strong>Statystyki użycia aplikacji na komputer</strong> — tylko jeśli się na nie zgodzisz. Co zawierają, opisuje sekcja 09")]
    [InlineData("Dane są powierzane wyłącznie dostawcom usług, z których korzystają serwis i aplikacja na komputer (podmiotom przetwarzającym w rozumieniu art. 28 RODO):")]
    [InlineData("<strong>Functional Software, Inc. (Sentry)</strong> — przyjmowanie i przechowywanie raportów o błędach i statystyk użycia aplikacji na komputer (sekcja 09); serwery we Frankfurcie (UE)")]
    [InlineData("transfer zabezpiecza program EU-U.S. Data Privacy Framework, a gdyby przestał obowiązywać, standardowe klauzule umowne")]
    [InlineData("raporty wysłane do 27 grudnia 2026 r. włącznie Sentry przechowuje najdłużej <strong>90 dni</strong>, a późniejsze najdłużej <strong>30 dni</strong>. Z kopii zapasowych Sentry raporty znikają najpóźniej 14 dni później")]
    [InlineData("<strong>Statystyki użycia aplikacji na komputer</strong> — przez okres, który Sentry ustala dla planu, z którego korzystamy; nie możemy go zmienić. Cofnięcie zgody na statystyki nie usuwa tego, co już trafiło do Sentry")]
    [InlineData("<strong>Prawo do cofnięcia zgody</strong> — zgodę na automatyczne raporty o błędach i na statystyki użycia aplikacji na komputer możesz w każdej chwili cofnąć w ustawieniach tej aplikacji (sekcja 09)")]
    [InlineData("Cofnięcie zgody nie wpływa na zgodność z prawem przetwarzania, którego dokonano przed jej cofnięciem")]
    [InlineData("Co wysyła aplikacja „LOTRO po Polsku”, opisuje sekcja 09")]
    [InlineData("Cel i podstawę przetwarzania danych przy połączeniach aplikacji na komputer opisuje sekcja 09")]
    [InlineData("Aplikacja na komputer łączy się też z serwisem GitHub. GitHub nie działa wtedy w naszym imieniu, lecz jest odrębnym administratorem danych (sekcja 09)")]
    [InlineData("<strong>Logi techniczne</strong> (w tym adresy IP), także z połączeń aplikacji na komputer — przechowywane do <strong>30 dni</strong>")]
    [InlineData("""<h2 id="desktop-app"><span class="sec-num">09</span> Aplikacja na komputer</h2>""")]
    [InlineData("Aplikacja „LOTRO po Polsku” nie wymaga konta")]
    [InlineData("Bez Twojej zgody nie wysyła statystyk użycia ani identyfikatora instalacji")]
    [InlineData("""Wersję systemu Windows i końcówkę pliku dziennika <code>data\LotroPoPolsku.log</code> wysyła tylko w raporcie o błędzie: gdy klikniesz „Wyślij raport” albo, jeśli się na to zgodzisz, sama po awarii""")]
    [InlineData("""Aplikacja wysyła dziennik instalatora <code>updates\update-install.log</code> tylko wtedy, gdy przy informacji o nieudanej aktualizacji klikniesz „Wyślij raport”""")]
    [InlineData("Aplikacja łączy się z trzema miejscami, a z trzecim tylko po kliknięciu „Wyślij raport” albo za Twoją zgodą:")]
    [InlineData("<strong>Nasz serwer</strong> (hosting: Hetzner, sekcja 04) — po kliknięciu „Graj” aplikacja pobiera aktualny plik z polskim tłumaczeniem")]
    [InlineData("Serwer otrzymuje adres IP, stałą nazwę programu i, jeśli plik jest już na Twoim komputerze, oznaczenie jego wersji")]
    [InlineData("To oznaczenie jest takie samo na każdym komputerze z tym samym plikiem, więc Cię nie identyfikuje")]
    [InlineData("Adres IP służy do wysłania odpowiedzi i ograniczenia zbyt częstych zapytań")]
    [InlineData("Może też trafić do logów technicznych, które przechowujemy do <strong>30 dni</strong>")]
    [InlineData("<strong>GitHub</strong> — przy uruchomieniu aplikacja sprawdza w serwisie GitHub, czy jest dostępna jej nowsza wersja")]
    [InlineData("pobiera ją i instaluje bez pytania, żeby poprawki, także te dotyczące bezpieczeństwa, trafiały do wszystkich")]
    [InlineData("Przy każdym takim połączeniu GitHub otrzymuje adres IP i stałą nazwę programu")]
    [InlineData("GitHub (GitHub, Inc. z USA lub GitHub B.V. z Holandii) jest odrębnym administratorem tych danych, a my ich nie otrzymujemy")]
    [InlineData("Dane mogą trafić do USA — GitHub opiera ich przekazywanie na standardowych klauzulach umownych i programie EU-U.S. Data Privacy Framework")]
    [InlineData("""Okres przechowywania ustala GitHub, a zasady opisuje w swoim <a href="https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement" target="_blank" rel="noopener">oświadczeniu o ochronie prywatności</a>""")]
    [InlineData("<strong>Sentry</strong> (Functional Software, Inc., sekcja 04) — po kliknięciu „Wyślij raport” aplikacja wysyła raport o błędzie")]
    [InlineData("Raport zawiera wersję aplikacji, systemu Windows i środowiska .NET, krok, który się nie udał, opis i czas błędu, miejsce błędu w kodzie programu, ostatnie 200 wierszy dziennika oraz Twój komentarz, jeśli go dodasz")]
    [InlineData("Raport o nieudanej aktualizacji aplikacji zamiast dziennika aplikacji zawiera dziennik instalatora z ostatniej próby aktualizacji (cały, a jeśli ma więcej niż 256 KB, jego koniec) oraz numer wersji, której nie udało się zainstalować")]
    [InlineData("Dziennik instalatora zawiera czas każdego kroku instalacji i strefę czasową komputera, wersję instalatora, wersję i architekturę systemu Windows, informację, czy instalator miał uprawnienia administratora, kilka ustawień systemu, od których zależy instalacja, ścieżki plików aplikacji, jej skrótów i folderu tymczasowego, daty i wersje plików aplikacji, nazwy programów, które w czasie instalacji używały plików aplikacji, oraz komunikaty o błędach")]
    [InlineData("Jeśli zgodzisz się na automatyczne raporty, po awarii aplikacja sama wysyła raport o niej przy następnym uruchomieniu, bez pytania")]
    [InlineData("Raport wysłany automatycznie ma też oznaczenie, że wysłano go bez kliknięcia")]
    [InlineData("Treść raportu wysyłanego przyciskiem możesz zobaczyć przed wysłaniem („Pokaż, co wyślemy”); raportu wysyłanego automatycznie aplikacja przed wysłaniem nie pokazuje")]
    [InlineData("Jeśli zgodzisz się na statystyki użycia, przy każdym uruchomieniu aplikacja wysyła wersję aplikacji, czas uruchomienia, losowy identyfikator instalacji i losowy identyfikator tego uruchomienia, a przy następnym uruchomieniu także to, czy poprzednie zakończyło się awarią i kiedy się zakończyło")]
    [InlineData("Oba identyfikatory są losowe: nie powstają z danych o Tobie ani o komputerze")]
    [InlineData("Przy każdej nowej wersji aplikacji, a także po wyłączeniu i ponownym włączeniu statystyk, powstaje nowy identyfikator instalacji, więc nie łączymy uruchomień różnych wersji")]
    [InlineData("""Aplikacja przechowuje go w pliku <code>data\session.json</code> i usuwa ten plik, gdy wyłączysz statystyki""")]
    [InlineData("Statystyki nie zawierają wersji systemu Windows ani dziennika, a raport o błędzie nie zawiera identyfikatora instalacji")]
    [InlineData("Sentry otrzymuje też adres IP, z którego wysyłasz raport lub statystyki, czas wysłania i stałą nazwę programu; w ustawieniach Sentry wyłączyliśmy zapisywanie adresu IP i przybliżonej lokalizacji, którą Sentry na jego podstawie ustala")]
    [InlineData("Instalator, który pobierasz przyciskiem na stronie instalacji, Twoja przeglądarka pobiera bezpośrednio z serwisu GitHub. GitHub otrzymuje wtedy Twój adres IP i dane przeglądarki i jest ich odrębnym administratorem, tak jak przy sprawdzaniu aktualizacji")]
    [InlineData("W raporcie aplikacja zastępuje nazwę konta Windows, ścieżkę folderu użytkownika i nazwę komputera tam, gdzie je rozpozna")]
    [InlineData("Ścieżka folderu gry zostaje. Mogą też zostać inne nazwy, na przykład nazwy Twoich własnych plików, oraz wiersze pliku z tłumaczeniem, który sam wskażesz w ustawieniach")]
    [InlineData("Jeśli chcesz, żebyśmy usunęli raport, napisz na adres podany w sekcji 08 i podaj ten numer")]
    [InlineData("Podstawą prawną przetwarzania danych przy połączeniach z naszym serwerem i z serwisem GitHub oraz w raportach o błędach wysłanych przyciskiem jest nasz prawnie uzasadniony interes (art. 6 ust. 1 lit. f RODO): dostarczenie tłumaczenia, o które prosisz, dbanie o to, żeby aplikacja była aktualna i bezpieczna, naprawianie błędów, które nam zgłaszasz, oraz ochrona naszego serwera przed nadużyciami. Wysłanie raportu przyciskiem jest dobrowolne")]
    [InlineData("Możesz w każdej chwili wnieść sprzeciw wobec tego przetwarzania (art. 21 RODO), pisząc na adres podany w sekcji 08")]
    [InlineData("Sprawdzania aktualizacji nie da się wyłączyć w aplikacji, ale połączenia ustają, gdy przestajesz jej używać")]
    [InlineData("Automatyczne raporty o błędach i statystyki użycia wysyłamy wyłącznie na podstawie Twojej zgody (art. 6 ust. 1 lit. a RODO)")]
    [InlineData("Aplikacja pyta o nią przy pierwszym uruchomieniu, osobno dla każdego z tych dwóch celów, a obie zgody są dobrowolne: aplikacja działa tak samo bez nich")]
    [InlineData("""Twoją odpowiedź zapisuje z datą w pliku <code>data\consent.json</code>""")]
    [InlineData("Każdą zgodę możesz w każdej chwili cofnąć jednym przełącznikiem w ustawieniach aplikacji; od tej chwili aplikacja nie wysyła już danych w tym celu")]
    [InlineData("Cofnięcie zgody nie usuwa danych, które już trafiły do Sentry. Jak długo Sentry je przechowuje, opisuje sekcja 07")]
    public async Task PrivacyPolicyPage_ShouldStateTheOwnersRuling_WhenAccessed(string statement)
    {
        // Act
        using HttpResponseMessage response = await ApiClient.Http.GetAsync(PrivacyPolicyPage);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain(statement);
    }

    [Theory]
    [InlineData("zaszyfrowane hasło")]
    [InlineData("wycofasz zgodę")]
    [InlineData("obejmuje okres do <strong>6 godzin</strong> wstecz")]
    [InlineData("Cookie zgody na pliki cookie")]
    [InlineData("zapoznałeś się z informacją o plikach cookie")]
    [InlineData("zwykle w ciągu kolejnej doby")]
    [InlineData("Przetwarzamy wyłącznie dane niezbędne do działania serwisu:")]
    [InlineData("zostaje na Twoim komputerze")]
    [InlineData("z dwoma miejscami")]
    [InlineData("Nie wysyła identyfikatora komputera ani statystyk użycia")]
    [InlineData("Całą treść raportu możesz zobaczyć przed wysłaniem")]
    [InlineData("OKRES PRZECHOWYWANIA STATYSTYK")]
    public async Task PrivacyPolicyPage_ShouldNotMakeAClaimTheSiteDoesNotKeep_WhenAccessed(string claim)
    {
        // Act
        using HttpResponseMessage response = await ApiClient.Http.GetAsync(PrivacyPolicyPage);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldNotContain(claim);
    }

    public PrivacyPolicyPageTests(AuthSystemApiFactory appFactory) : base(appFactory) { }
}
