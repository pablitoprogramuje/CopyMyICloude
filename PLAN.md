# Plan rozwoju CopyMyICloude

## Cel i miara sukcesu

Użytkownik ma przenieść bibliotekę około **38 000 plików i 200 GB** z iPhone’a lub iCloud do wybranego katalogu Windows lub na NAS. Po przerwaniu wraca do tej samej lokalizacji. Może zwolnić miejsce dopiero po sprawdzeniu kopii. Domyślna operacja pozostawia źródło bez zmian.

Punktem odniesienia jest zgłoszone 30 zdjęć na godzinę w aplikacji Zdjęcia. Na tym samym zbiorze porównamy liczbę plików na godzinę, MB/s oraz czas od rozpoczęcia skanowania do potwierdzenia ostatniego pliku. Pomiar obejmie również weryfikację, ponowienia i błędy. Wynik zależy od telefonu, chmury, sieci i dysku.

| Średnia prędkość całego zadania | Orientacyjny czas dla 200 GB |
| --- | --- |
| 5 MB/s | 11 godz. 7 min |
| 10 MB/s | 5 godz. 33 min |
| 20 MB/s | 2 godz. 47 min |
| 40 MB/s | 1 godz. 23 min |

To przeliczenie dziesiętnych GB i MB. Podane wartości służą do planowania czasu, a rzeczywistą wydajność ustalimy w próbie na sprzęcie.

## Przebieg pracy

1. **Wybierz źródło.** iPhone przez USB, Zdjęcia w iCloud, iCloud Drive albo zwykły folder. Przy braku dostępu ekran podpowiada, co włączyć. Hasło i kod logowania wpisuje się wyłącznie w aplikacji Apple.
2. **Odczytaj listę.** W tle pobieramy nazwy, ścieżki i rozmiary. Widoczny licznik rośnie. Rezygnujemy z automatycznego dekodowania tysięcy miniaturek i pobierania zdjęć na etapie przeglądania.
3. **Zaznacz pliki.** Jeden plik, widoczne wyniki wyszukiwania, niewielka próbka lub cała biblioteka. Filtry obejmują zdjęcia, filmy i pozostałe pliki. Licznik uwzględnia także zaznaczenia poza bieżącym filtrem.
4. **Wskaż archiwum.** Lokalny katalog, dysk mapowany lub ścieżka UNC, np. `\\NAS\Archiwum\iPhone`. Sprawdzamy dostępność i wolne miejsce. Zachowujemy podkatalogi. Rozłączne źródło i cel chronią przed zapętleniem importu.
5. **Rozpocznij transfer.** Widać bieżący plik, liczbę ukończonych pozycji, postęp, prędkość zapisu, pozostały czas oraz liczbę błędów. Można wstrzymać, wznowić lub zatrzymać pracę.
6. **Przejrzyj wynik.** Raport rozdziela nowe kopie, istniejące identyczne pliki, błędy i usunięcia. Ścieżki i sumy kontrolne pozostają lokalnie.
7. **Opcjonalnie zwolnij miejsce.** Domyślnie wyłączone pole wyboru udostępnia dwa tryby. W trybie końcowym potwierdzenie następuje po udanym kopiowaniu. W trybie bieżącym potwierdzenie następuje przed startem, a każdy plik lub komplet powiązanych plików jest usuwany po zweryfikowaniu jego kopii. Anulowanie nie cofa wcześniejszych usunięć. Ekran pokazuje źródło, cel, liczbę pozycji oraz ostrzeżenie o synchronizacji między urządzeniami.

## Etapy i kryteria odbioru

| Etap | Zakres | Warunek zakończenia |
| --- | --- | --- |
| 1. Projekt | Nazwa, logo, ikona Windows, plan, repozytorium prywatne | Pliki można otworzyć na GitHubie |
| 2. Mechanizm kopiowania | Zapis strumieniowy, kontrola ścieżek, kolizje, raport i ponowne uruchomienie | Testy porównują bajty, wymuszają awarię i kontrolują brak nadpisania |
| 3. Źródła | Windows Portable Devices dla USB, foldery iCloud dla Windows, źródło lokalne | Działa wykrywanie, ręczny wybór, odczyt i czytelna obsługa braku urządzenia |
| 4. Okno aplikacji | Polski interfejs WPF, zaznaczenia, wyszukiwanie, sterowanie i prędkości | Duża lista pozostaje użyteczna, a transfer odbywa się w tle |
| 5. Usuwanie | Osobny etap po zgodzie, ponowne porównanie kopii i źródła, dziennik wyniku | Zmieniony plik, niepełna grupa albo błąd blokuje usunięcie |
| 6. Wydanie lokalne | Kompilacja .NET 10 dla Windows x64, samodzielny EXE, instrukcja | Program startuje, kopiuje próbkę i poprawnie kończy pracę |
| 7. Próby na sprzęcie | USB, iCloud, NAS i utrata połączenia | Zapis wyników, porównanie z dotychczasowym importem i ocena kompletności |

## Architektura i bezpieczeństwo danych

- **Windows 11 x64 i .NET 10 WPF.** Lokalna aplikacja okienkowa. Brak własnego serwera, kont użytkowników i telemetrii. Logowanie do NAS obsługuje Windows. Aplikacja nie przechowuje haseł.
- **USB.** Windows Portable Devices odczytuje obiekty dostępne po odblokowaniu i zatwierdzeniu zaufania. Jeden strumień na urządzenie ogranicza konflikty sterownika. Nie wszystkie dane aplikacji iOS są dostępne przez USB. Oryginały znajdujące się wyłącznie w chmurze wymagają pobrania lub użycia źródła iCloud.
- **iCloud.** Czytamy pliki udostępnione przez iCloud dla Windows. Dostawca pobiera zawartość na żądanie. Potrzeba wolnego miejsca także na dysku pamięci podręcznej. Przy małym dysku pracujemy partiami. Kopia zawiera wersje plików widoczne w Windows. Osobne testy obejmą HEIC, MOV, DNG, AAE, edycje i Live Photos. Albumy, historia zmian i uprawnienia udostępniania wykraczają poza archiwum plików.
- **Spójność.** Podczas odczytu obliczamy SHA-256 i sprawdzamy długość. Zapisujemy pod unikatową nazwą tymczasową w katalogu docelowym, opróżniamy bufory i ponownie odczytujemy wynik. Dopiero zgodność pozwala nadać nazwę końcową. Identyczną kopię można wykorzystać przy kolejnym uruchomieniu. Różne treści o tej samej nazwie rozróżnia fragment sumy.
- **Przerwanie.** Zakończone pliki zostają. Po ponownym skanowaniu i wybraniu tego samego celu porównujemy ich zawartość. Niedokończony plik kopiujemy od początku. Po awaryjnym wyłączeniu mogą pozostać pliki `.partial`, które nie są dowodem wykonania kopii.
- **Usuwanie.** Nie kasujemy katalogów ani nie opróżniamy kosza. Błąd blokuje końcowe usuwanie całej partii. W trybie bieżącym błąd zatrzymuje dalsze usuwanie, a wykonane wcześniej operacje pozostają w raporcie. Sprawdzamy widoczne pliki towarzyszące o tej samej nazwie bazowej. Przed każdym usunięciem jeszcze raz sprawdzamy zawartość źródła i archiwum. Plik zmieniony w źródle zostaje razem ze swoim zestawem i nie wstrzymuje pozostałych w trybie końcowym. Inny błąd zatrzymuje dalsze usuwanie. Wynik operacji Windows nie potwierdza jeszcze zakończenia synchronizacji na serwerach Apple.
- **Ograniczenia.** Synchronizacja iCloud może usunąć zdjęcia również z pozostałych urządzeń. Kopia plików nie gwarantuje zachowania niewidocznych składników biblioteki Apple. Przed porządkowaniem cennych zbiorów zalecamy drugą niezależną kopię i próbne odtworzenie.

## Plan testów i pomiarów

| Próba | Oczekiwany wynik |
| --- | --- |
| 38 000 wpisów i 200 GB deklarowanej objętości | Poprawny licznik 64-bitowy, płynne przewijanie i filtrowanie bez pobierania treści |
| Różne katalogi, polskie znaki, plik pusty, duży film | Poprawne ścieżki, zgodne bajty i czytelna obsługa wyjątków |
| Dwa pliki o tej samej nazwie i rozmiarze, różnej treści | Obie wersje zostają zachowane |
| Pauza, anulowanie, ponowny start | Ukończone kopie nie są zapisywane ponownie |
| Utrata USB, brak miejsca, rozłączenie SMB, zmiana źródła | Błąd widoczny w raporcie, brak usuwania po niepełnej kopii |
| Cel wewnątrz źródła, łącza, błędna nazwa | Operacja zablokowana przed zapisem w niepożądanym miejscu |
| Próbne usuwanie na danych jednorazowych | W obu trybach tylko potwierdzone pozycje. Zmiana kopii blokuje usunięcie, przerwanie w trybie bieżącym zachowuje pozostałe źródła |
| Ten sam zestaw 100 zdjęć i 3 filmów przez USB oraz iCloud na SSD i NAS | Osobne wyniki czasu skanu, transferu i weryfikacji, liczby błędów i zajętości dysku |
| Przeniesienie pełnej biblioteki | Raport rozlicza każdą pozycję. Przed usunięciem sprawdzamy losowe zdjęcia, filmy i zestawy Live Photo |

## Kolejne usprawnienia po pomiarach

1. Ograniczyć ponowny odczyt USB przy wznowieniu, o ile identyfikatory urządzenia i metadane okażą się stabilne. Przy usuwaniu zachować pełne porównanie.
2. Dobrać liczbę równoległych operacji dla iCloud i NAS. Zmierzyć rzeczywistą wydajność przy 1, 2 i 4 strumieniach.
3. Rozważyć automatyczne zwalnianie pamięci podręcznej po zweryfikowaniu obsługi tej funkcji przez dostawcę iCloud.
4. Dodać podgląd zdjęcia na żądanie i grupowanie według daty wykonania bez zmiany zawartości oryginału.

## Dokumentacja dostawców

- [Apple o imporcie przez USB](https://support.apple.com/pl-pl/120267)
- [Apple o pobieraniu zdjęć w Windows](https://support.apple.com/pl-pl/guide/icloud-windows/icw2ed20ffd1/icloud)
- [Apple o usuwaniu na zsynchronizowanych urządzeniach](https://support.apple.com/pl-pl/guide/icloud-windows/icw5c1e2d1a7/icloud)
- [Apple o zarządzaniu przestrzenią w iCloud Drive](https://support.apple.com/pl-pl/121314)
- [Microsoft o wyniku usuwania obiektu WPD](https://learn.microsoft.com/en-us/windows/win32/api/portabledeviceapi/nf-portabledeviceapi-iportabledevicecontent-delete)
