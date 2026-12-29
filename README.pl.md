[English](README.md) | **Polski**

# AmbientBrightness

Wieloplatformowa aplikacja w trayu (Windows / Linux), która mierzy jasność otoczenia kamerą i automatycznie reguluje jasność każdego monitora według osobnej, edytowalnej krzywej.

## Pobieranie
Najnowsze wydanie: [GitHub Releases (latest)](https://github.com/Guziec94/AmbientBrightness/releases/latest)

## Wymagania
- Kamera (USB / wbudowana)
- **Windows 10/11**: ekran wbudowany (WMI) lub monitor zewnętrzny z włączonym DDC/CI w OSD.
- **Linux**: działa *out of the box* dla ekranu laptopa i w KDE Plasma 6; dla sprzętowego DDC/CI na monitorach zewnętrznych aplikacja sama proponuje konfigurację uprawnień `/dev/i2c-*` przez `pkexec`.

*(Paczki z Releases są self-contained — nie wymagają osobnej instalacji .NET.)*

## Funkcje
- **Ikona w trayu**: żółta (aktywna), pomarańczowa (trwa jednorazowy pomiar i ustawianie jasności), czerwona (aktywna, ale kamera jest zajęta), szara (wyłączona); menu PPM z pozycją `Kamera zajęta — szczegóły…` na samej górze (gdy kamera jest zajęta), szybkim przełączaniem, rozwijanym podmenu `Ustaw jasność teraz` (`Wszystkie monitory` lub wybrany ekran), ustawieniami, oknem `O programie` i wyjściem. Przy 2+ aktywnych monitorach tooltip jest wieloliniowy ze skróconymi nazwami.
- **Osobne krzywe per monitor**: interaktywny edytor krzywej dla każdego wykrytego ekranu (domyślnie: `25→25%`, `230→75%`), szybkie presety (`Łagodna` / `Zrównoważona` / `Jasna`), osobny checkbox aktywacji, natychmiastowy zapis i zamykanie okien klawiszem `Esc`.
- **Zarządzanie monitorami**: asynchroniczne ładowanie, automatyczne odświeżanie po podłączeniu/wybudzeniu ekranu (z debounce), przycisk ręcznego skanowania (`↻`), obsługa wyłączonych ekranów oraz przełącznik (`👁`) pokazujący nieobsługiwane ekrany bez DDC/CI (Windows i Linux).
- **Regulacja i benchmark**: suwak interwału (`0 s`–`5 min`), wygładzanie EMA, histereza oraz benchmark szybkości wszystkich monitorów (`⚡`) z ostrzeżeniem o epilepsji i możliwością anulowania.
- **Ustawienia kamery (`⚙`)**: dioda statusu kamery (zielona = aktywna, czerwona = nieaktywna) obok etykiety `Kamera`, wybór rozdzielczości/FPS, opcjonalny podgląd na żywo, sekcja testu odczytu z panelem `Debug` i obsługa zajętej kamery.
- **Personalizacja**: język (`Polski` / `English`), motyw (`System` / `Jasny` / `Ciemny`), `Uruchamiaj z systemem` i `Resetuj ustawienia` (z potwierdzeniem).

## Dokumentacja (Wiki)
- [Jak to działa](https://github.com/Guziec94/AmbientBrightness/wiki/How-it-works-PL) — backendy jasności, uprawnienia KDE/I2C, przechwytywanie V4L2, wygładzanie
- [Budowanie i testy](https://github.com/Guziec94/AmbientBrightness/wiki/Build-and-tests-PL) — uruchamianie, publikacja single-file, testy jednostkowe
- [Struktura projektu](https://github.com/Guziec94/AmbientBrightness/wiki/Project-structure-PL) — układ katalogów i główne pliki
- [Znane ograniczenia](https://github.com/Guziec94/AmbientBrightness/wiki/Known-limitations-PL) — uwagi platformowe i bieżące ograniczenia

## Licencja
Copyright (C) 2026 Tomasz Braczyński

Ten projekt jest udostępniany na licencji **GNU General Public License v3.0** — szczegóły znajdują się w pliku [LICENSE](LICENSE).

## Wsparcie
Spodobała się aplikacja? [Postaw mi kawę na PayPal](https://www.paypal.com/paypalme/Guziec94)

---
*Uwaga: projekt powstaje przy wsparciu narzędzi AI.*
