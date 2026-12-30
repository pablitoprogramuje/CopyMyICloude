# CopyMyICloude na macOS

Osobna aplikacja w SwiftUI dla macOS 14 lub nowszego. Korzysta z tych samych zasad co wersja dla Windows: kopia przez plik tymczasowy, kontrola SHA-256 i usuwanie wyłącznie sprawdzonych pozycji.

**Stan:** kod przygotowano bez dostępu do Maca. Przed użyciem trzeba go skompilować, uruchomić testy i przejść próby opisane niżej.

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
| iPhone przez USB | Czyta pliki przez ImageCaptureCore w trybie oryginałów. iPhone z włączonymi Zdjęciami w iCloud może odmówić usuwania przez kabel. |
| Folder lub iCloud Drive | Kopiuje wskazany folder. Usunięte pliki trafiają do Kosza. Pakiety macOS, np. biblioteki Zdjęć i niektóre dokumenty Pages, są pomijane. |

- W Zdjęciach trzeba włączyć **Zdjęcia w iCloud** i poczekać na synchronizację listy. Optymalizacja miejsca na Macu nie przeszkadza.
- Zdjęcia zapisywane są w folderach `rok-miesiąc`. Wersja po edycji ma dopisek `(edycja)`. Ten układ różni się od kopii z Windows, więc wybierz na NAS osobny folder.
- Usuwanie jest dostępne po całym zadaniu. macOS sam pyta o zgodę, a zdjęcia trafiają do „Ostatnio usunięte”.
- Seria zdjęć jest usuwana tylko wtedy, gdy skopiowano wszystkie jej elementy.
- Pozycje z udostępnionej biblioteki zdjęć znikną po usunięciu także u innych osób. Program ich nie wyróżnia.
- Raporty są w `~/Library/Application Support/CopyMyICloude/Raporty`.

## Próby przed użyciem

1. `./Mac/zbuduj.sh` kończy się bez błędów, a testy przechodzą.
2. Aplikacja się otwiera, prosi o dostęp do Zdjęć i pokazuje listę zgodną z liczbą w aplikacji Zdjęcia.
3. Kopia 10 pozycji, w tym Live Photo, filmu 4K i zdjęcia edytowanego. Rozmiar, rozdzielczość i kodek zgadzają się z oryginałem. Film otwiera się z archiwum.
4. Ponowne kopiowanie do tego samego folderu oznacza wszystko jako „Już jest”.
5. Pauza, zatrzymanie oraz odłączenie iPhone’a i NAS w trakcie pracy. Częściowe pliki nie zostają pod docelową nazwą.
6. Usunięcie jednego zbędnego zdjęcia. Odmowa w oknie systemu niczego nie usuwa, a zgoda przenosi je do „Ostatnio usunięte”.
7. Dopiero potem większe porcje.
