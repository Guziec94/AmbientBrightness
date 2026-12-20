[English](README.md) | **Polski**

# AmbientBrightness

Wieloplatformowa aplikacja w trayu (Avalonia UI, Windows / Linux): mierzy jasność otoczenia kamerą i automatycznie reguluje jasność wybranych monitorów według osobnej edytowalnej krzywej dla każdego monitora.

> Aplikacja jest rozwijana w stylu *vibe coding* (współtworzona z AI).

## Pobieranie
Najnowsze wydanie: [GitHub Releases (latest)](https://github.com/Guziec94/AmbientBrightness/releases/latest)

## Wymagania
- .NET 8 SDK
- Kamera (USB / wbudowana)
- **Windows 10/11**: WMI (ekran wbudowany) lub DDC/CI w OSD monitora (monitory zewnętrzne).
- **Linux**: `/sys/class/backlight/*` (ekran wbudowany; przy braku uprawnień zapisu automatyczny fallback na `systemd-logind` D-Bus `SetBrightness` — działa *out of the box* bez roota i reguł udev), **KDE Plasma 6 `org.kde.ScreenBrightness` D-Bus** (monitory zewnętrzne *out of the box*; do sprzętowego DDC/CI w OSD zamiast ściemniania programowego wymagane są uprawnienia RW do `/dev/i2c-*` w grupie `i2c` — aplikacja sama je sprawdza i proponuje konfigurację przez `pkexec`), `ddcutil` (fallback dla monitorów zewnętrznych poza KDE, opcjonalne), `v4l-utils` (`v4l2-ctl`, opcjonalny fallback do listy rozdzielczości/FPS).

## Uruchomienie
    dotnet run -c Release

## Publikacja do jednego pliku
Windows:
    dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

Linux:
    dotnet publish -c Release -r linux-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

## Funkcje
- **Tray (Avalonia 12 `TrayIcon`)**: ikona słońca (złota = aktywna, szara = wyłączona lub kamera zajęta).
  Menu PPM: `Automatyczna regulacja` (zsynchronizowana z ustawieniami), `Kamera zajęta — szczegóły…` (gdy niedostępna), `Ustaw jasność teraz`, `Ustawienia…`, `O programie…`, `Zakończ`. Kliknięcie otwiera ustawienia. Tooltip na Linuxie działa przez StatusNotifierItem w KDE Plasma; przy 2+ aktywnych monitorach jest wieloliniowy ze skróconymi nazwami wyświetlaczy (maks. 12 znaków + `…`).
- **Dwukolumnowe okno ustawień**: lewa kolumna zawiera wygląd/język, parametry regulacji, przycisk `Napraw uprawnienia DDC/CI (I2C)` na Linuxie (ukryty na Windowsie, wyszarzony gdy uprawnienia są już aktywne) oraz przycisk `O programie` na dole; szersza prawa kolumna zawiera nagłówek `Monitory` z przełącznikiem widoczności nieobsługiwanych ekranów (`👁`) i przyciskiem ponownego skanowania (`↻`), ładowane asynchronicznie zakładki monitorów z krzywą oraz kartę bieżącego odczytu (z panelem `Debug` wyrównanym do góry obok wyniku) o wyrównanej wysokości obu kolumn.
- **Wygląd i język**: wybór języka (`Polski` / `English`, zasoby `.resx`), motywu (`System` / `Jasny` / `Ciemny` z podglądem na żywo) oraz opcja `Uruchamiaj z systemem` (rejestr Windows lub `~/.config/autostart/ambientbrightness.desktop` na Linuxie).
- **Wybór kamery i wiele monitorów**: kamera zapamiętywana po nazwie z fallbackiem do indeksu; każdy wykryty monitor ma własną zakładkę z checkboxem `Kontroluj jasność tego wyświetlacza` oraz osobną krzywą w ramce (domyślna krzywa: `25→25%`, `230→75%`). Wyłączone w systemie wyświetlacze zachowują zakładkę z odznaczonym i zablokowanym checkboxem (z tooltipem), wyszarzoną krzywą oraz zachowanym stanem zapisanym w ustawieniach, i są pomijane w regulacji, tooltipie traya oraz benchmarku. Na Linuxie zewnętrzne ekrany bez obsługi DDC/CI (np. TV po HDMI) są domyślnie ukryte i można je wyświetlić przyciskiem z ikoną oka (informacyjna zakładka).
- **Parametry regulacji**: suwak `Interwał pomiaru (s)` (`0 s`–`5 min`, nieliniowa skala, z tooltipem), **benchmark szybkości wszystkich monitorów (`⚡`)** (z ostrzeżeniem o epilepsji przed startem, anulowaniem przez `Esc`/zamknięcie okna, listą wyników wszystkich ekranów i doborem interwału pod najwolniejszy), `Wygładzanie (EMA)` (`0.05–1.00`, z tooltipem), `Histereza (%)` (`0–20`, z tooltipem).
- **Edytor krzywej (na zakładkę monitora)**: opis osi i skrótów w tooltipie na wykresie. Oś X = jasność z kamery (`0–255`), oś Y = jasność monitora (`0–100%`). Od punktu aktualnego odczytu biegną przerywane linie pomocnicze do obu osi. LPM zaznacza/przesuwa/dodaje punkt, PPM lub `Delete`/`Backspace` usuwa (min. 2). Zaznaczony punkt (pomarańczowy) można precyzyjnie przesuwać strzałkami (`±1`, z `Shift` `±5`). Stabilne sortowanie zachowuje zaznaczenie przy równym `Luma`.
- **Ustawienia kamery (`⚙`)**: rozdzielczości i obsługiwane FPS (DirectShow `IAMStreamConfig` na Windows / natywne `ioctl` V4L2 na Linuxie z fallbackiem na `v4l2-ctl`) oraz opcjonalny podgląd na żywo (domyślnie wyłączony) z ramką, wskaźnikiem ładowania, rzeczywistym FPS, pulą buforów `WriteableBitmap` i porzucaniem zaległych klatek.
- **Sekcja `Test odczytu` na żywo**: zasilana wspólnym serwisem `AmbientLightService` (odświeża się automatycznie według wybranego interwału bez przerywania sterowania jasnością ekranu), wyświetla wynik (`Wynik: … / 255 → …%`) oraz checkbox `Debug` z parametrami kamery.
- **Natychmiastowy zapis i skróty**: zmiany w ustawieniach zapisują się atomowo (`settings.json.tmp` → `settings.json`) i działają od razu (przeciąganie krzywej/suwaka ma debounce `200 ms` z natychmiastowym zrzutem przy zamknięciu okna; zmiana języka przeładowuje okno). Wyłączenie `Automatyczna regulacja` zatrzymuje `AmbientLightService` i natychmiast zwalnia kamerę. Przycisk `O programie` (z numerem wersji, linkiem do repozytorium i PayPal) znajduje się na dole lewej kolumny, a `Esc` zamyka każde okno.
- **Obsługa zajętej kamery**: gdy inna aplikacja (np. Teams) używa kamery, utrzymywana jest ostatnia jasność, ikona szarzeje, a na Windows 11 w menu PPM pojawia się propozycja otwarcia ustawień współdzielenia kamery.

Ustawienia zapisują się w `%APPDATA%\AmbientBrightness\settings.json` (Windows) lub `~/.config/AmbientBrightness/settings.json` (Linux).

## Jak to działa
- Przy interwale `> 1 s` kamera otwierana jest tylko na czas pomiaru (kilka klatek rozgrzewki + 1 klatka pomiarowa); przy `0–1 s` uchwyt przechwytywania pozostaje cały czas otwarty dla najmniejszych opóźnień. Jeden wspólny serwis `AmbientLightService` zasila jednocześnie sterowanie jasnością ekranu i podgląd na żywo na krzywej.
- Na Windowsie luminancja Rec.601 liczona jest bezpośrednio ze średniej BGR (`Cv2.Mean`); na Linuxie natywny backend V4L2 w czystym C# (`libc` `open`/`ioctl`/`mmap`/`poll`) odczytuje formaty `YUYV`/`MJPEG`/`NV12`/`GREY` bez zależności od OpenCV i narzędzi CLI.
- Podgląd na żywo pozostaje w natywnym trybie auto-ekspozycji (bez zapisu do rejestrów sprzętowych), natomiast pomiar na czas odczytu chwilowo blokuje domyślne/środkowe wartości ekspozycji i wzmocnienia (`gain`), a po zwolnieniu uchwytu przywraca poprzednie ustawienia — daje to stabilny pomiar w pełnym słońcu bez psucia obrazu w innych aplikacjach.
- Wygładzanie (EMA) + konfigurowalna histereza, żeby jasność nie „pływała”.
- Backendy jasności:
  - Windows: WMI (laptop), DDC/CI przez `dxva2.dll` (monitory zewnętrzne — wymaga włączonego DDC/CI w OSD monitora; zakresy `(min, max)` są buforowane per monitor).
  - Linux: `/sys/class/backlight/*` z fallbackiem na `systemd-logind` D-Bus (`busctl`/`gdbus`, laptop), KDE Plasma 6 `org.kde.ScreenBrightness` D-Bus (monitory zewnętrzne ze stabilnymi ID opartymi o nazwę, weryfikacją DRM/EDID odfiltrowującą nieaktualne wpisy odłączonych ekranów z PowerDevil i sprzętowym pomiarem VCP `0x10` po `/dev/i2c-*` dopasowanym przez DRM EDID w benchmarku), oraz fallback `ddcutil` VCP `0x10` (monitory zewnętrzne poza KDE, z cache listy wyświetlaczy).
- Uprawnienia I2C na Linuxie: gdy wykryto monitor zewnętrzny i brakuje uprawnień RW do `/dev/i2c-*`, aplikacja pyta przy starcie (oraz przez przycisk w ustawieniach) o ich nadanie przez `pkexec` (grupa `i2c` + reguła udev + `udevadm reload/trigger`). Przy odmowie regulacja nadal działa w dotychczasowym trybie KDE.

## Testy
    dotnet run --project tests/AmbientBrightness.Tests/AmbientBrightness.Tests.csproj

Lekki zestaw testów (bez dodatkowych zależności NuGet) sprawdzający `BrightnessMapper`, migrację profili monitorów w `AppSettings`, `CameraPlatform.NormalizeLuma`, `LinuxV4l2Interop`, `LinuxBacklightBackend.IsOutputEnabled`, `LinuxDdcBackend`, `KdeScreenBrightnessBackend`, `LinuxI2cDdcReader` (odpowiedzi DDC/CI i EDID), `LinuxI2cPermissions` oraz `TrayApp.ShortenMonitorName`.

## Znane ograniczenia
- Część sterowników nie udostępnia bieżącej ekspozycji / wzmocnienia w trybie auto — w takim przypadku używana jest surowa luminancja klatki.
- Włączenie „Współdzielenia kamery wielu aplikacjom” w Windows 11 pozwala używać kamery równolegle z Teams, ale może ograniczyć wybór rozdzielczości (np. tylko `1280×720`).
- Natywne przechwytywanie V4L2, sterowanie podświetleniem przez `systemd-logind` oraz sterowanie monitorem zewnętrznym przez KDE Plasma 6 `org.kde.ScreenBrightness` + `libddcutil5` (`/dev/i2c-*`) zostały przetestowane na Kubuntu 26.10 (KDE Plasma / Wayland, DELL S3422DWG); samodzielny fallback przez CLI `ddcutil` nie był jeszcze testowany na fizycznym sprzęcie.
- Po nadaniu uprawnień do grupy `i2c` na Linuxie wymagane jest wylogowanie/ponowne zalogowanie (lub restart), aby sesja i KDE PowerDevil zaczęły używać sprzętowego DDC/CI.
- Wykrywanie nieobsługiwanych monitorów zewnętrznych (bez DDC/CI, przełącznik z ikoną oka) oraz filtrowanie nieaktualnych wpisów po EDID działają obecnie wyłącznie na Linuxie.

## Struktura projektu
- `App.axaml` / `App.axaml.cs` / `Program.cs` — start aplikacji Avalonia (`FluentTheme`, motyw, język).
- `Configuration/` — ustawienia (`AppSettings`), profile monitorów (`MonitorProfile`), punkty krzywej (`CurvePoint`), autostart Windows/Linux (`Autostart`).
- `Platform/` — uruchamianie krótkich narzędzi CLI z timeoutem (`ProcessRunner`).
- `Resources/` — zasoby `.resx` (`Strings.resx`, `Strings.en.resx`) i typowany wrapper (`Strings.cs`).
- `Camera/`:
  - wspólne: `AmbientLightService`, `CameraPlatform`, `CameraLightSensor`, `CameraPreviewService`, `CameraModels`.
  - `Windows/` — `DirectShowInterop` (enumeracja kamer i `IAMStreamConfig`).
  - `Linux/` — `LinuxV4l2Capture` (natywne przechwytywanie V4L2 przez `libc`, enumeracja formatów/rozdzielczości/FPS, odczyt ekspozycji i `gain`), `LinuxV4l2Interop` (`/sys/class/video4linux` z filtrem `index == 0`, fallback `v4l2-ctl`).
- `Brightness/`:
  - wspólne: `BrightnessMapper`, `IBrightnessBackend`, `MonitorOption`, `BrightnessController`.
  - `Windows/` — `WmiBrightnessBackend`, `DdcBrightnessBackend`, `MonitorNative`.
  - `Linux/` — `LinuxBacklightBackend`, `KdeScreenBrightnessBackend`, `LinuxDdcBackend`, `LinuxI2cDdcReader`, `LinuxI2cPermissions`.
- `UI/` — tray (`TrayApp`), ikona (`TrayIconFactory`), wspólne helpery layoutu (`UiHelpers`), edytor krzywej (`CurveEditorControl`), okna (`SettingsWindow`, `CameraSettingsWindow`, `AboutWindow`, `DialogWindow`).
- `tests/AmbientBrightness.Tests/` — testy jednostkowe mapowania krzywej, migracji profili, tooltipa oraz backendów/parserów Linux.

## Licencja
Copyright (C) 2026 Tomasz Braczyński

Ten projekt jest udostępniany na licencji **GNU General Public License v3.0** — szczegóły znajdują się w pliku [LICENSE](LICENSE).

## Wsparcie
Spodobała się aplikacja? [Postaw mi kawę na PayPal](https://www.paypal.com/paypalme/Guziec94)
