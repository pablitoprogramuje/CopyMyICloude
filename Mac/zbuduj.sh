#!/bin/zsh
# Buduje CopyMyICloude.app i archiwum ZIP w katalogu Mac/wynik.
# Zmienna PODPIS przyjmuje nazwe certyfikatu. Domyslnie podpis lokalny (ad hoc).
set -euo pipefail
cd "${0:A:h}"
WERSJA="$(<WERSJA)"
COMMIT="$(git rev-parse --short HEAD 2>/dev/null || echo lokalna)"

swift build -c release
BIN="$(swift build -c release --show-bin-path)"
"$BIN/Testy"

APP="wynik/CopyMyICloude.app"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN/CopyMyICloude" "$APP/Contents/MacOS/"
sed -e "s/@WERSJA@/$WERSJA/" -e "s/@COMMIT@/$COMMIT/" Info.plist > "$APP/Contents/Info.plist"
plutil -lint "$APP/Contents/Info.plist"

IKONY="$(mktemp -d)/Ikona.iconset"
mkdir -p "$IKONY"
for r in 16 32 128 256; do
  sips -z $r $r ../CopyMyICloude/Logo.png --out "$IKONY/icon_${r}x${r}.png" >/dev/null
  sips -z $((r * 2)) $((r * 2)) ../CopyMyICloude/Logo.png --out "$IKONY/icon_${r}x${r}@2x.png" >/dev/null
done
iconutil -c icns "$IKONY" -o "$APP/Contents/Resources/Ikona.icns"
rm -rf "${IKONY:h}"

# Wzmocnione srodowisko blokuje wstrzykniecie obcej biblioteki, ktora przejelaby dostep do Zdjec.
OPCJE=(--force --options runtime --entitlements Uprawnienia.entitlements)
[[ -n "${PODPIS:-}" ]] && OPCJE+=(--timestamp)
codesign "${OPCJE[@]}" --sign "${PODPIS:--}" "$APP"
codesign --verify --strict "$APP"
ZIP="wynik/CopyMyICloude-mac-$WERSJA-$(uname -m).zip"
rm -f "$ZIP"
ditto -c -k --keepParent "$APP" "$ZIP"
shasum -a 256 "$ZIP"
