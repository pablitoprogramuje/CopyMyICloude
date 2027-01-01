<p align="center"><img src="CopyMyICloude/Logo.png" width="104" alt="Logo CopyMyICloude"></p>

# CopyMyICloude

Aplikacja dla Windows 11 x64 do archiwizowania zdjęć, filmów i plików z iPhone’a oraz iCloud na dysku lokalnym lub sieciowym. Interfejs jest po polsku. Wersję dla macOS opisuje [osobna instrukcja](Mac/README.md).

[Plan i kryteria odbioru](PLAN.md) · [Logo](CopyMyICloude/Logo.png) · [Ikona Windows](CopyMyICloude/CopyMyICloude.ico)

![Widok listy na danych przykładowych](docs/lista.png)

## Pierwsze kopiowanie

1. Uruchom `CopyMyICloude.exe`. Wersja samodzielna zawiera środowisko .NET i nie wymaga instalatora.
2. Wybierz źródło zgodnie z tabelą poniżej i kliknij **Odczytaj pliki**. Skanowanie pobiera metadane. Czas na odczyt listy jest zależny od urządzenia.
3. Wybierz **Zaznacz → Pierwsze 10 widocznych**. Kliknięcie pojedynczego wiersza zmienia jego zaznaczenie. Pole wyszukiwania uwzględnia nazwy plików i folderów.
4. Użyj **Wybierz folder lub NAS** albo wklej pełną ścieżkę, np. `D:\Archiwum` lub `\\NAS\Zdjecia\iPhone`. Połączenie z udziałem wcześniej otwórz w Eksploratorze plików. Wybierz miejsce poza folderami synchronizowanymi i rozłączne ze źródłem.
5. Pozostaw opcję **Usuń pliki ze źródła** wyłączoną. Kliknij **Kopiuj**. Po zakończeniu otwórz kilka zdjęć oraz odtwórz film z katalogu docelowego.
6. Po udanej próbie wybierz większą grupę. **Wszystkie widoczne** i **Ctrl+A** dodają aktualne wyniki do zaznaczenia. Próbki 10, 100 i 1000 zastępują zaznaczenie. Przed zmianą zestawu możesz użyć **Wyczyść zaznaczenie**. Licznik zawiera również pozycje ukryte przez filtr.

| Źródło | Przygotowanie | Zakres |
| --- | --- | --- |
| iPhone przez USB | Zainstaluj Urządzenia Apple, użyj kabla do transmisji danych, odblokuj iPhone’a i stuknij **Zaufaj**. Podłącz jeden telefon. Wcześniej [włącz zachowywanie oryginałów](#ustawienie-iphonea-przed-kopiowaniem). | Pliki udostępnione przez Windows Portable Devices, głównie zdjęcia i filmy. Przy optymalizacji miejsca [pobierz oryginały](https://support.apple.com/pl-pl/120267) albo użyj iCloud. |
| Zdjęcia w iCloud | Zaloguj się w iCloud dla Windows, włącz Zdjęcia i zaczekaj na synchronizację listy. W razie potrzeby użyj **Wskaż**. | [Zdjęcia i filmy udostępniane w Eksploratorze](https://support.apple.com/pl-pl/guide/icloud-windows/icw2ed20ffd1/icloud). |
| iCloud Drive | [Włącz iCloud Drive](https://support.apple.com/pl-pl/guide/icloud-windows/icw0144825a5/icloud). Wskaż lokalizację, jeśli została zmieniona. | Pliki i podfoldery dostępne przez klienta Apple. |
| Folder na dysku | Wskaż dowolny zwykły katalog z danymi. | Lokalne próby działania oraz porządkowanie wcześniej pobranych plików. |

Program pracuje na dokładnie tych plikach, które udostępnia Windows. Nie uzyskuje dostępu do prywatnych katalogów aplikacji iOS. Zestaw widoczny w Windows może nie obejmować wszystkich składników Live Photo, oryginałów sprzed edycji ani albumów i historii zmian. Przy ręcznym wyborze źródła uważnie sprawdź jego ścieżkę.

## Kilka zadań jednocześnie

Każde źródło ma własną listę, folder docelowy i zadanie. Podczas kopiowania z iCloud wybierz po lewej **iPhone przez USB** i uruchom kolejne. Postęp zadań w tle widać przy nazwach źródeł. Pauza i zatrzymanie dotyczą widocznego źródła. W jednym źródle działa jedno zadanie naraz. Zadania dzielą przepustowość dysku i sieci.

## Pamięć źródła

### Ustawienie iPhone’a przed kopiowaniem

1. Na iPhonie otwórz **Ustawienia → Aplikacje → Zdjęcia**, a w starszych wersjach iOS **Ustawienia → Zdjęcia**.
2. W części **Przenieś na Maca lub PC** wybierz **Zachowaj oryginały**.
3. Odłącz i ponownie podłącz telefon, odblokuj go i kliknij **Odśwież**. Zdjęcia zapisane jako HEIC powinny mieć na liście typ HEIC, a nie JPG.

Przy ustawieniu **Automatycznie** telefon konwertuje zdjęcia i filmy w trakcie przesyłania. Może wtedy przekazać puste pliki, które aplikacja oznacza jako błąd i pozostawia w telefonie.

### Miejsce w telefonie

Po wybraniu **iPhone przez USB** aplikacja odczytuje zajęte i wolne miejsce z urządzenia przez Windows Portable Devices. Przycisk **Odśwież pamięć** powtarza pomiar bez ponownego skanowania zdjęć. W trakcie usuwania aplikacja ponawia odczyt na granicy kolejnych operacji, najwyżej raz na pięć sekund, oraz na końcu. Telefon może zgłaszać zmianę z opóźnieniem. Licznik usuniętych plików pokazuje sumę rozmiarów pozycji, dla których urządzenie zgłosiło powodzenie.

Po wybraniu **Zdjęcia w iCloud** lub **iCloud Drive** aplikacja wyszukuje folder zarejestrowany w Windows i odczytuje listę. Nie trzeba przypinać całej zawartości do dysku. Zwykły import przez USB działa również bez zainstalowanego iCloud. Do importu z chmury potrzebne jest włączenie wybranej usługi w iCloud dla Windows.

Pasek iCloud pokazuje rozmiar plików w Windows. Pod nim, dla Zdjęć w iCloud, aplikacja podaje rozmiar oryginałów i filmów Live Photo w chmurze oraz liczbę plików dostępnych w innej wersji. Dane pochodzą z lokalnej bazy iCloud dla Windows, otwieranej tylko do odczytu. Pasek maleje dopiero po potwierdzonym usunięciu. Przycisk **Miejsce w iCloud** otwiera aplikację Apple z [wykresem całego konta](https://support.apple.com/pl-pl/guide/icloud-windows/icwb50af6a77/icloud). Obejmuje on również inne usługi i kopie zapasowe. Podczas pierwszej synchronizacji zaczekaj na zakończenie aktualizacji w aplikacji Apple i ponownie odczytaj listę. W razie wykrycia zmian odśwież ją przed rozpoczęciem usuwania.

**Ważne przy pełnym iCloud** — [Apple ostrzega](https://support.apple.com/pl-pl/108922), że po przekroczeniu limitu miejsca usuniętych zdjęć i filmów może nie dać się odzyskać. Sprawdź kopię na drugim niezależnym nośniku.

## Oryginały w Zdjęciach iCloud

Rozmiar folderu w Windows może różnić się od rozmiaru w iCloud, bo Windows nie zawsze udostępnia oryginał. Takie pozycje są oznaczone na liście i **pozostają w iCloud, dopóki nie wyrazisz osobnej zgody**. Można je kopiować, a raport zapisuje powód w polu `Note`.

Przy włączonym usuwaniu, po zakończeniu kopiowania, aplikacja pokazuje okno decyzji. Obok siebie widać rozmiar, rozdzielczość, kodek i liczbę klatek kopii oraz oryginału, a także to, co stracisz. Możesz zaznaczyć pojedyncze pliki, całą grupę albo wszystkie. Domyślnie nic nie jest zaznaczone. Zgoda dotyczy tylko bieżącego zadania. Pozycji niepewnych nie można usunąć.

| Oznaczenie | Znaczenie |
| --- | --- |
| Inna wersja | Windows udostępnia wersję edytowaną lub zmniejszoną. Pod rozmiarem widać rozmiar oryginału. |
| Konwersja | iCloud zamienia film HEVC na zgodny format podczas pobierania. Rozmiar na liście jest szacunkowy do chwili pobrania. |
| Bez filmu Live | W Windows jest samo zdjęcie Live Photo, bez części filmowej. |
| Bez RAW | W iCloud jest druga wersja zdjęcia, której Windows nie udostępnia. |
| Niepewny | Brakuje danych potwierdzających oryginał, np. po zmianie formatu bazy przez Apple. |

### Oryginały zgrane inną drogą

Przed oknem decyzji aplikacja przeszukuje folder docelowy wraz z podfolderami. Porównuje pliki o rozmiarze oryginału z podpisem treści zapisanym przez iCloud. Ten sam podpis musi mieć każda kopia uznana za pełną. Zgodny plik, np. zgrany przez USB albo pobrany z iCloud.com, uznaje za pełną kopię niezależnie od nazwy. Dla Live Photo potrzebna jest też część filmowa. Pobrane archiwum ZIP trzeba wcześniej rozpakować do folderu docelowego. Tuż przed usunięciem podpis jest liczony ponownie. Raport podaje ścieżkę znalezionego oryginału. Przy edytowanych plikach w archiwum zostaje oryginał oraz wersja po edycji udostępniona przez Windows.

Jeśli chcesz zachować pełną jakość, oryginały takich plików pobierz z iCloud.com albo przez USB. Tuż przed usunięciem aplikacja ponownie sprawdza dane oryginału. Jedna oznaczona pozycja chroni cały zestaw o tej samej nazwie bazowej. Pobieranie konwertowanego filmu może chwilowo kończyć się błędem iCloud. Aplikacja ponawia je do sześciu razy, a plik bez odpowiedzi iCloud przez 90 sekund odkłada i próbuje pobrać jeszcze raz na końcu zadania. Po 8 takich plikach z rzędu zatrzymuje kopiowanie. Konwertowane filmy nie wliczają się do tego limitu.

## Pusty odczyt lub utrata telefonu

Komunikat o pustym pliku oznacza, że telefon podał rozmiar, ale nie przekazał danych. Oryginał może być tylko w iCloud albo iPhone nie przygotował zgodnej wersji. W ustawieniach Zdjęć na iPhonie wybierz **Zachowaj oryginały** przy przenoszeniu na Maca lub PC, podłącz telefon ponownie i odśwież listę. Po utracie połączenia USB kopiowanie zatrzymuje się, a pozostałe pliki czekają na ponowne uruchomienie.

## iCloud nie pobiera plików

Po wygaśnięciu logowania iCloud dla Windows nadal pokazuje listę zdjęć, ale ich nie pobiera. Aplikacja rozpoznaje to po powtarzających się odmowach w dzienniku iCloud, ostrzega przed startem i zatrzymuje trwające kopiowanie. Otwórz aplikację iCloud, zaloguj się ponownie, otwórz jedno zdjęcie w Eksploratorze i uruchom kopiowanie do tego samego folderu. Dziennik nie jest udokumentowany przez Apple, więc brak ostrzeżenia nie potwierdza logowania.

Z iCloud aplikacja pobiera do sześciu plików naraz. W pomiarach 12 i 24 pobrania nie przyspieszyły kopiowania, bo ogranicza je proces iCloud w Windows. Plik, którego zawartości serwer nie znalazł, dostaje jedną powtórkę na końcu zadania i pozostaje w iCloud. Do zamknięcia aplikacji kolejne zadania próbują go pobrać tylko raz.

## Duże biblioteki i wznawianie

- **200 GB danych** wymaga odpowiedniej ilości miejsca na dysku docelowym. iCloud może pobrać dodatkową lokalną kopię na dysk systemowy, nawet jeśli celem jest NAS. Przy kopiowaniu bez usuwania aplikacja zwalnia pobraną zawartość po sprawdzeniu kopii. Plików, które były na dysku wcześniej, nie zwalnia. Przy usuwaniu po całym zadaniu pobrane pliki zostają na dysku do potwierdzenia, więc potrzeba miejsca na obie kopie. Po sprawdzeniu archiwum możesz użyć dostępnej w Eksploratorze funkcji [zwalniania miejsca na komputerze](https://support.apple.com/pl-pl/guide/icloud-windows/icw55f49dfab/icloud).
- Podczas kopiowania widać prędkość nowych zapisów z ostatnich kilku sekund i szacowany czas na podstawie postępu. Porównywanie istniejących plików, weryfikacja oraz pobieranie z chmury mogą chwilowo obniżyć prędkość zapisu do zera. Licznik ukończonych operacji obejmuje również błędy.
- **Pauza** i **Zatrzymaj** działają po powrocie z trwającej operacji urządzenia lub systemu plików. Ukończone kopie pozostają na dysku. Po rozłączeniu odczytaj listę ponownie, wybierz ten sam cel i zakres, a następnie kliknij **Kopiuj**.
- Przy wznowieniu program porównuje zawartość plików za pomocą SHA-256. Identycznego pliku nie zapisuje ponownie. Nadal odczytuje jego zawartość po obu stronach. Przy kopiowaniu bez usuwania kopię oryginału, którego nie ma na dysku, sprawdza podpisem z bazy iCloud i nie pobiera go drugi raz. Dla różnych treści o tej samej nazwie dodaje fragment sumy do nowej nazwy. Zajęcie również tej nazwy inną zawartością zgłasza jako błąd.
- Każda nowa kopia powstaje w pliku tymczasowym na dysku docelowym. Dopiero po kontroli rozmiaru i porównaniu sumy zapisanych danych z odczytem źródła program nadaje jej docelową nazwę. Po awarii niedokończony plik jest kopiowany od początku. Pozostałości `.cmic-*.partial` nie są gotowymi kopiami.

## Dwa tryby usuwania

**Usuwanie jest domyślnie wyłączone.** Zanim zaczniesz usuwać, przygotuj drugą niezależną kopię ważnych danych. Usunięcia [zdjęć](https://support.apple.com/pl-pl/guide/icloud-windows/icw5c1e2d1a7/icloud) i [plików iCloud Drive](https://support.apple.com/pl-pl/121314) mogą dotyczyć wszystkich synchronizowanych urządzeń. Traktuj operację jako nieodwracalną.

| Tryb | Moment potwierdzenia | Co się stanie po błędzie |
| --- | --- | --- |
| Po całym zadaniu | Po skopiowaniu i sprawdzeniu wszystkich wybranych pozycji. To zalecany tryb. | Pliki z błędem i ich zestawy pozostają w źródle. Okno potwierdzenia podaje ich liczbę, a usunąć można tylko sprawdzone kopie. Plik zmieniony w źródle po skopiowaniu zostaje razem ze swoim zestawem, a pozostałe są usuwane dalej. Każdy inny błąd, na przykład zmiana kopii w archiwum, zatrzymuje usuwanie. |
| Po każdym pliku lub zestawie | Przed rozpoczęciem zadania. Program czeka na skopiowanie widocznych plików o tej samej nazwie bazowej w danym katalogu. | Wcześniejsze usunięcia pozostają w mocy. Program może kontynuować kopiowanie, a dalsze usuwanie jest zablokowane. |

Oba tryby obejmują również istniejące kopie o identycznej treści. Przed usunięciem program ponownie weryfikuje źródło i kopię. Puste pliki, nieznane rozmiary i brak wybranych elementów powiązanego zestawu blokują usuwanie. Parowanie na podstawie nazwy jest przybliżeniem. Urządzenie może odmówić usunięcia. Sprawdź wynik synchronizacji w aplikacji Apple. Program nie opróżnia albumu „Ostatnio usunięte”. Usunięte zdjęcia mogą zajmować w nim miejsce w telefonie do 30 dni. Opróżnij go dopiero po sprawdzeniu kopii, bo tej operacji nie można cofnąć.

### Usuwanie ze Zdjęć w iCloud wymaga OneDrive’a

iCloud dla Windows przy starcie szuka zainstalowanego OneDrive’a. Gdy go nie znajdzie, wyłącza wysyłanie usunięć: zdjęcia znikają z komputera, ale pozostają w iCloud i zajmują miejsce. Zachowanie stwierdzono w dzienniku iCloud 15.11. Apple go nie opisuje. Aplikacja pokazuje wtedy ostrzeżenie nad listą i przed potwierdzeniem usuwania. Przycisk **Jak to naprawić?** otwiera instrukcję.

1. Sprawdź kopie. Po ponownym uruchomieniu iCloud może wysłać także wcześniejsze usunięcia. Oryginały, których nie masz w archiwum, pobierz wcześniej z iCloud.com.
2. Zainstaluj OneDrive’a poleceniem `winget install --id Microsoft.OneDrive -e --source winget` albo ze [strony Microsoft](https://www.microsoft.com/microsoft-365/onedrive/download). Nie włączaj kopii zapasowej folderu Obrazy.
3. Uruchom ponownie komputer, otwórz iCloud i zaczekaj na synchronizację.
4. Usuń na próbę jedno zdjęcie i sprawdź na iCloud.com, czy trafiło do „Ostatnio usuniętych”.

Brak ostrzeżenia nie potwierdza, że usuwanie działa. Bez OneDrive’a zdjęcia można usunąć na iCloud.com. Kopiowanie go nie wymaga.

## Prywatność i raporty

Dane dostępowe obsługują Apple i Windows. Aplikacja nie wysyła telemetrii. W `%LOCALAPPDATA%\CopyMyICloude` pozostają ostatni katalog docelowy oraz lokalne raporty JSONL. Przycisk **Raporty** otwiera folder zawierający nazwy plików, ścieżki, wyniki, sumy SHA-256 i komunikaty błędów. Raportu z prywatnymi ścieżkami nie dołączaj do publicznych zgłoszeń.

## Kompilacja lokalna

Wymagany jest Windows x64 z SDK .NET 10. W PowerShell w katalogu repozytorium wykonaj kolejno poniższe polecenia.

```powershell
dotnet build CopyMyICloude.slnx -c Release
dotnet run --project Testy -c Release --no-build
dotnet publish CopyMyICloude/CopyMyICloude.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

Testy korzystają z jednorazowego katalogu tymczasowego. Zestaw obejmuje kolizje nazw, zmiany po weryfikacji, pauzę, anulowanie, przerwany odczyt, usuwanie na sztucznych danych oraz listę 38 000 wpisów. Próba WPD sprawdza interfejsy systemowe i liczbę urządzeń. Transfer z rzeczywistego telefonu, synchronizację z iCloud i zapis na konkretnym NAS trzeba zweryfikować osobno.

Próby pliku chmurowego wymagają katalogu tymczasowego poza `AppData`. W przeciwnym razie są pomijane z komunikatem. Ustaw wtedy zmienne `TMP` i `TEMP` na inny katalog. Opcja `--logowanie` sprawdza dziennik iCloud na tym komputerze.

Dodatkowo `dotnet run --project Testy -c Release --no-build -- --icloud` sprawdza wykrywanie folderów bez odczytu ich zawartości. Opcja `--okno` zapisuje podglądy interfejsu na danych przykładowych w bieżącym katalogu.

Warianty diagnostyki sprzętu wymagają jawnego wywołania. Opcja `--lista usb`, `--lista zdjecia` lub `--lista drive` odczytuje metadane i podaje zbiorcze liczby bez nazw. Opcje `--odczyt usb` oraz `--odczyt zdjecia` dodatkowo odczytują do pamięci do trzech zdjęć o rozmiarze do 16 MB i porównują sumy SHA-256. iCloud może pobrać te zdjęcia do pamięci podręcznej. Opcja `--konwersja` pobiera z iCloud do trzech najmniejszych konwertowanych filmów i kopiuje je do katalogu tymczasowego. Opcja `--parametry` ze ścieżką pliku podaje rozdzielczość, kodek i liczbę klatek. Opcja `--oryginaly` ze ścieżką archiwum podaje liczbę rozpoznanych oryginałów. Diagnostyka nie usuwa plików użytkownika.
