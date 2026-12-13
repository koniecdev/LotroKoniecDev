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
    [InlineData("oraz aplikacja na komputer <strong>„LOTRO po Polsku”</strong> przetwarzają dane osobowe")]
    [InlineData("Przetwarzamy wyłącznie dane niezbędne do działania serwisu i aplikacji na komputer oraz raporty o błędach, które wysyłasz z tej aplikacji:")]
    [InlineData("<strong>Raporty o błędach aplikacji na komputer</strong> — tylko gdy klikniesz w niej „Wyślij raport”. Co zawiera raport, opisuje sekcja 09")]
    [InlineData("Dane są powierzane wyłącznie dostawcom usług, z których korzystają serwis i aplikacja na komputer (podmiotom przetwarzającym w rozumieniu art. 28 RODO):")]
    [InlineData("<strong>Functional Software, Inc. (Sentry)</strong> — przyjmowanie i przechowywanie raportów o błędach aplikacji na komputer (sekcja 09); serwery we Frankfurcie (UE)")]
    [InlineData("transfer zabezpiecza program EU-U.S. Data Privacy Framework, a gdyby przestał obowiązywać, standardowe klauzule umowne")]
    [InlineData("raporty wysłane do 27 grudnia 2026 r. włącznie Sentry przechowuje najdłużej <strong>90 dni</strong>, a późniejsze najdłużej <strong>30 dni</strong>. Z kopii zapasowych Sentry raporty znikają najpóźniej 14 dni później")]
    [InlineData("Co wysyła aplikacja „LOTRO po Polsku”, opisuje sekcja 09")]
    [InlineData("Cel i podstawę przetwarzania danych przy połączeniach aplikacji na komputer opisuje sekcja 09")]
    [InlineData("Aplikacja na komputer łączy się też z serwisem GitHub. GitHub nie działa wtedy w naszym imieniu, lecz jest odrębnym administratorem danych (sekcja 09)")]
    [InlineData("<strong>Logi techniczne</strong> (w tym adresy IP), także z połączeń aplikacji na komputer — przechowywane do <strong>30 dni</strong>")]
    [InlineData("""<h2 id="desktop-app"><span class="sec-num">09</span> Aplikacja na komputer</h2>""")]
    [InlineData("Aplikacja „LOTRO po Polsku” nie wymaga konta")]
    [InlineData("Nie wysyła identyfikatora komputera ani statystyk użycia")]
    [InlineData("""Wersję systemu Windows i końcówkę pliku dziennika <code>data\LotroPoPolsku.log</code> wysyła tylko w raporcie o błędzie, gdy klikniesz „Wyślij raport”""")]
    [InlineData("Aplikacja łączy się z trzema miejscami, a z trzecim tylko po tym kliknięciu:")]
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
    [InlineData("Całą treść raportu możesz zobaczyć przed wysłaniem („Pokaż, co wyślemy”)")]
    [InlineData("Sentry otrzymuje też adres IP, z którego wysyłasz raport, czas wysłania i stałą nazwę programu; w ustawieniach Sentry wyłączyliśmy zapisywanie adresu IP i przybliżonej lokalizacji, którą Sentry na jego podstawie ustala")]
    [InlineData("W raporcie aplikacja zastępuje nazwę konta Windows, ścieżkę folderu użytkownika i nazwę komputera tam, gdzie je rozpozna")]
    [InlineData("Ścieżka folderu gry zostaje. Mogą też zostać inne nazwy, na przykład nazwy Twoich własnych plików, oraz wiersze pliku z tłumaczeniem, który sam wskażesz w ustawieniach")]
    [InlineData("Jeśli chcesz, żebyśmy usunęli raport, napisz na adres podany w sekcji 08 i podaj ten numer")]
    [InlineData("Podstawą prawną przetwarzania danych przy tych połączeniach, także w raportach o błędach, jest nasz prawnie uzasadniony interes (art. 6 ust. 1 lit. f RODO): dostarczenie tłumaczenia, o które prosisz, dbanie o to, żeby aplikacja była aktualna i bezpieczna, naprawianie błędów, które nam zgłaszasz, oraz ochrona naszego serwera przed nadużyciami. Wysłanie raportu jest dobrowolne")]
    [InlineData("Możesz w każdej chwili wnieść sprzeciw wobec tego przetwarzania (art. 21 RODO), pisząc na adres podany w sekcji 08")]
    [InlineData("Sprawdzania aktualizacji nie da się wyłączyć w aplikacji, ale połączenia ustają, gdy przestajesz jej używać")]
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
