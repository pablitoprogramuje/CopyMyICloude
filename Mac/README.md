# CopyMyICloude na macOS

Osobna aplikacja w SwiftUI dla macOS 14 lub nowszego. Korzysta z tych samych zasad co wersja dla Windows: kopia przez plik tymczasowy, kontrola SHA-256 i ponowne wykorzystanie gotowych kopii.

**Stan:** kod przygotowano bez dostępu do Maca. **Wersja 1.0 tylko kopiuje.** Kod usuwania jest w rdzeniu i ma testy, ale aplikacja go nie włącza. Przed użyciem trzeba go skompilować, uruchomić testy i przejść próby opisane niżej.

## Budowanie

Wymagany jest Xcode albo jego narzędzia wiersza poleceń (`xcode-select --install`).

```zsh
./Mac/zbuduj.sh
```

Skrypt kompiluje program, uruchamia testy i tworzy `Mac/wynik/CopyMyICloude.app` oraz archiwum ZIP z sumą SHA-256. Numer wersji pochodzi z pliku `Mac/WERSJA`. Domyślny podpis jest lokalny, więc po każdej budowie macOS może ponownie zapytać o dostęp do Zdjęć. Na innym Macu aplikacja będzie zablokowana do czasu zgody w ustawieniach Prywatność i ochrona. Certyfikat można podać w zmiennej `PODPIS`.

## Różnice względem Windows

| Źródło | Działanie na Macu |
| --- | --- |
| Zdjęcia i iCloud | Czyta bibliotekę Zdjęć przez PhotoKit. Pobiera z iCloud oryginały, filmy Live Photo, RAW, a przy edycji także wersję po zmianach i jej opis. Nie potrzebuje porównywania z gorszą kopią, które jest w Windows. |
| iPhone przez USB | Czyta pliki przez ImageCaptureCore w trybie oryginałów. |
| Folder lub iCloud Drive | Kopiuje wskazany folder. Pakiety macOS, np. biblioteki Zdjęć i niektóre dokumenty Pages, są pomijane. |

- W Zdjęciach trzeba włączyć **Zdjęcia w iCloud** i poczekać na synchronizację listy. Optymalizacja miejsca na Macu nie przeszkadza.
- Zdjęcia zapisywane są w folderach `rok-miesiąc`. Wersja po edycji ma dopisek `(edycja)`. Ten układ różni się od kopii z Windows, więc wybierz na NAS osobny folder.
- Raporty są w `~/Library/Application Support/CopyMyICloude/Raporty`.

## Próby przed użyciem

1. `./Mac/zbuduj.sh` kończy się bez błędów, a testy przechodzą.
2. Aplikacja się otwiera, prosi o dostęp do Zdjęć i pokazuje listę zgodną z liczbą w aplikacji Zdjęcia.
3. Kopia 10 pozycji, w tym Live Photo, filmu 4K i zdjęcia edytowanego. Rozmiar, rozdzielczość i kodek zgadzają się z oryginałem. Film otwiera się z archiwum.
4. Ponowne kopiowanie do tego samego folderu oznacza wszystko jako „Już jest”.
5. Pauza, zatrzymanie oraz odłączenie iPhone’a i NAS w trakcie pracy. Częściowe pliki nie zostają pod docelową nazwą.
6. Dopiero potem większe porcje.

## Przed włączeniem usuwania

Usuwanie włącza parametr `removal` w `Transfer`. Najpierw trzeba usunąć te braki:

- **Ta sama lokalizacja pod dwiema ścieżkami.** Źródło i archiwum są porównywane po ścieżkach, a ten sam udział NAS może być zamontowany dwa razy. Potrzebne są identyfikatory systemu plików.
- **Kontrola końcowa w folderze.** Archiwum i zatrzymanie zadania trzeba sprawdzić wewnątrz bloku `NSFileCoordinator`, tuż przed przeniesieniem do Kosza.
- **Pauza w trakcie kontroli końcowej.** Wznowienie powinno rozpocząć sprawdzanie całej partii od początku.
- **Zdjęcia zmienione tuż przed żądaniem.** Obiekty przekazane do PhotoKit trzeba pobrać i porównać po kontroli archiwum.
- **Zestawy na iPhonie.** Zdjęcie i film Live Photo należy łączyć po `relatedUUID`, a nazwę traktować pomocniczo. Trzeba też obsłużyć `didRemove`.
- **Zestawy w zwykłym folderze.** Zdjęcie i film o tej samej nazwie muszą być jedną rodziną.
- **Dodatkowy strumień zasobów.** Pliki z niepustym `com.apple.ResourceFork` powinny być tylko kopiowane.
- **Spóźnione żądania USB.** Po przekroczeniu czasu żądanie trzeba unieważnić i rozliczyć jego wynik.

Do poprawy jest też wznawianie: folder docelowy jest przeglądany osobno dla każdego pliku, a wariant z dopiskiem sumy nie jest rozpoznawany, gdy brakuje nazwy podstawowej.
