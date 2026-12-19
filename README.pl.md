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
- **Linux**: `/sys/class/backlight/*` (ekran wbudowany; przy braku uprawnień zapisu automatyczny fallback na `systemd-logind` D-Bus `SetBrightness` — działa *out of the box* bez roota i reguł udev), `ddcutil` (monitory zewnętrzne, opcjonalne), `v4l-utils` (`v4l2-ctl`, opcjonalny fallback do listy rozdzielczości/FPS).

## Uruchomienie
    dotnet run -c Release

## Publikacja do jednego pliku
Windows:
    dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

Linux:
    dotnet publish -c Release -r linux-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

## Funkcje
- **Tray (Avalonia 12 `TrayIcon`)**: ikona słońca (złota = aktywna, szara = wyłączona lub kamera zajęta).
  Menu PPM: `Automatyczna regulacja` (zsynchronizowana z ustawieniami), `Kamera zajęta — szczegóły…` (gdy niedostępna), `Ustaw jasność teraz`, `Ustawienia…`, `O programie…`, `Zakończ`. Kliknięcie otwiera ustawienia. Tooltip na Linuxie działa przez StatusNotifierItem w KDE Plasma.
- **Dwukolumnowe okno ustawień**: lewa kolumna zawiera wygląd/język, parametry regulacji oraz przycisk `O programie` na dole; prawa kolumna zawiera zakładki monitorów z krzywą oraz kartę bieżącego odczytu (wyrównana wysokość obu kolumn).
- **Wygląd i język**: wybór języka (`Polski` / `English`, zasoby `.resx`), motywu (`System` / `Jasny` / `Ciemny` z podglądem na żywo) oraz opcja `Uruchamiaj z systemem` (rejestr Windows lub `~/.config/autostart/ambientbrightness.desktop` na Linuxie).
- **Wybór kamery i wiele monitorów**: kamera zapamiętywana po nazwie z fallbackiem do indeksu; każdy wykryty monitor ma własną zakładkę z checkboxem `Kontroluj jasność tego wyświetlacza` oraz osobną krzywą w ramce.
- **Parametry regulacji**: suwak `Interwał pomiaru (s)` (`0 s`–`5 min`, nieliniowa skala, z tooltipem), `Wygładzanie (EMA)` (`0.05–1.00`, z tooltipem), `Histereza (%)` (`0–20`, z tooltipem).
- **Edytor krzywej (na zakładkę monitora)**: opis osi i skrótów w tooltipie na wykresie. Oś X = jasność z kamery (`0–255`), oś Y = jasność monitora (`0–100%`). Od punktu aktualnego odczytu biegną przerywane linie pomocnicze do obu osi. LPM zaznacza/przesuwa/dodaje punkt, PPM lub `Delete`/`Backspace` usuwa (min. 2). Zaznaczony punkt (pomarańczowy) można precyzyjnie przesuwać strzałkami (`±1`, z `Shift` `±5`). Stabilne sortowanie zachowuje zaznaczenie przy równym `Luma`.
- **Ustawienia kamery (`⚙`)**: rozdzielczości i obsługiwane FPS (DirectShow `IAMStreamConfig` na Windows / natywne `ioctl` V4L2 na Linuxie z fallbackiem na `v4l2-ctl`) oraz opcjonalny podgląd na żywo (domyślnie wyłączony) z ramką, wskaźnikiem ładowania i rzeczywistym FPS.
- **Sekcja `Test odczytu` na żywo**: zasilana wspólnym serwisem `AmbientLightService` (odświeża się automatycznie według wybranego interwału bez przerywania sterowania jasnością ekranu), wyświetla wynik (`Wynik: … / 255 → …%`) oraz checkbox `Debug` z parametrami kamery.
- **Natychmiastowy zapis i skróty**: każda zmiana w ustawieniach zapisuje się i działa od razu (brak przycisku `Zapisz`; zmiana języka przeładowuje okno). Wyłączenie `Automatyczna regulacja` zatrzymuje `AmbientLightService` i natychmiast zwalnia kamerę. Przycisk `O programie` (z numerem wersji, linkiem do repozytorium i PayPal) znajduje się na dole lewej kolumny, a `Esc` zamyka każde okno.
- **Obsługa zajętej kamery**: gdy inna aplikacja (np. Teams) używa kamery, utrzymywana jest ostatnia jasność, ikona szarzeje, a na Windows 11 w menu PPM pojawia się propozycja otwarcia ustawień współdzielenia kamery.

Ustawienia zapisują się w `%APPDATA%\AmbientBrightness\settings.json` (Windows) lub `~/.config/AmbientBrightness/settings.json` (Linux).

## Jak to działa
- Przy interwale `> 1 s` kamera otwierana jest tylko na czas pomiaru (kilka klatek rozgrzewki + 1 klatka pomiarowa); przy `0–1 s` uchwyt przechwytywania pozostaje cały czas otwarty dla najmniejszych opóźnień. Jeden wspólny serwis `AmbientLightService` zasila jednocześnie sterowanie jasnością ekranu i podgląd na żywo na krzywej.
- Na Windowsie luminancja Rec.601 liczona jest bezpośrednio ze średniej BGR (`Cv2.Mean`); na Linuxie natywny backend V4L2 w czystym C# (`libc` `open`/`ioctl`/`mmap`/`poll`) odczytuje formaty `YUYV`/`MJPEG`/`NV12`/`GREY` bez zależności od OpenCV i narzędzi CLI.
- Podgląd na żywo pozostaje w natywnym trybie auto-ekspozycji (bez zapisu do rejestrów sprzętowych), natomiast pomiar na czas odczytu chwilowo blokuje domyślne/środkowe wartości ekspozycji i wzmocnienia (`gain`), a po zwolnieniu uchwytu przywraca poprzednie ustawienia — daje to stabilny pomiar w pełnym słońcu bez psucia obrazu w innych aplikacjach.
- Wygładzanie (EMA) + konfigurowalna histereza, żeby jasność nie „pływała”.
- Backendy jasności:
  - Windows: WMI (laptop), DDC/CI przez `dxva2.dll` (monitory zewnętrzne — wymaga włączonego DDC/CI w OSD monitora).
  - Linux: `/sys/class/backlight/*` z fallbackiem na `systemd-logind` D-Bus (`busctl`/`gdbus`, laptop), `ddcutil` VCP `0x10` (monitory zewnętrzne, z cache listy wyświetlaczy).

## Testy
    dotnet run --project tests/AmbientBrightness.Tests/AmbientBrightness.Tests.csproj

Lekki zestaw testów (bez dodatkowych zależności NuGet) sprawdzający `BrightnessMapper`, migrację profili monitorów w `AppSettings` oraz parsery `LinuxV4l2Interop` i `LinuxDdcBackend`.

## Znane ograniczenia
- Część sterowników nie udostępnia bieżącej ekspozycji / wzmocnienia w trybie auto — w takim przypadku używana jest surowa luminancja klatki.
- Włączenie „Współdzielenia kamery wielu aplikacjom” w Windows 11 pozwala używać kamery równolegle z Teams, ale może ograniczyć wybór rozdzielczości (np. tylko `1280×720`).
- Natywne przechwytywanie V4L2 oraz sterowanie podświetleniem przez `systemd-logind` na Linuxie zostały przetestowane na Kubuntu 26.10 (KDE Plasma / Wayland); obsługa monitorów zewnętrznych przez `ddcutil` nie była jeszcze testowana na fizycznym sprzęcie.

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
  - `Linux/` — `LinuxBacklightBackend`, `LinuxDdcBackend`.
- `UI/` — tray (`TrayApp`), ikona (`TrayIconFactory`), wspólne helpery layoutu (`UiHelpers`), edytor krzywej (`CurveEditorControl`), okna (`SettingsWindow`, `CameraSettingsWindow`, `AboutWindow`, `DialogWindow`).
- `tests/AmbientBrightness.Tests/` — testy jednostkowe mapowania krzywej i parserów Linux.

## Wsparcie
Spodobała się aplikacja? [Postaw mi kawę na PayPal](https://www.paypal.com/paypalme/Guziec94)
