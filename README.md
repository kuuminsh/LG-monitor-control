# MonCtl: LG monitora vadība bez LG aplikācijas

**MonCtl** ir maza Windows teknes aplikācija LG monitoru iestatījumu vadībai no datora: spilgtums, kontrasts, skaļums, preseti, ievades pārslēgšana un karstie taustiņi.
Tā aizstāj LG OnScreen Control / LG Switch aplikāciju, kas ir lēna, smagnēja un sūta nezināmus datus (telemetriju).

**Kam tas domāts:** LG monitoru īpašniekiem uz Windows 10/11, kuri grib vadīt monitoru no datora bez LG programmatūras.
Rakstīts un pārbaudīts uz **LG UltraGear 32GX850A**. Pamatfunkcijas (DDC/CI) strādā ar jebkuru monitoru, kas atbalsta DDC/CI. USB ievades pārslēgšana strādā ar LG monitoriem, kuriem ir „HID I2C” USB tilts.

> Neoficiāls projekts, nav saistīts ar LG Electronics. „LG” un „UltraGear” ir LG Electronics preču zīmes.

*English: a tiny, telemetry-free replacement for LG OnScreen Control on Windows. It is a tray app plus CLI for brightness, contrast, volume, presets, hotkeys and input switching, using DDC/CI over the video cable and LG's USB "HID I2C" bridge. Built with the C# compiler that ships with Windows, with no dependencies and no network code. Tested on an LG 32GX850A.*

## Īpašības

- **~67 KB**, viens `.exe`, startē uzreiz, ~30 MB RAM
- **Nav tīkla koda vispār**: avotā nav ne `System.Net`, ne HTTP, ne telemetrijas. Pārbaudi pats: `Select-String -Path src\*.cs -Pattern 'Net|Http|Socket|Web'`
- Uzbūvēts ar Windows iebūvēto C# kompilatoru, tāpēc nekas nav jāinstalē un nekas netiek lejupielādēts
- Vadība notiek caur **DDC/CI** pa video kabeli (Windows `dxva2.dll`) un, ja pieslēgts, pa monitora USB kabeli

## Uzbūvēt

```powershell
pwsh -File .\build.ps1
```
(Windows PowerShell 5 pēc noklusējuma bloķē skriptus. Tur lieto `powershell -ExecutionPolicy Bypass -File .\build.ps1`.)

Rezultāts: `bin\MonCtl.exe` (tekne) un `bin\MonCtlCli.exe` (komandrinda).

## Lietošana

**Kreisais klikšķis** uz ikonas teknē atver paneli ar spilgtumu, kontrastu, skaļumu un presetiem. Bultiņas un peles ritenītis uzreiz maina spilgtumu.
**Labais klikšķis** atver izvēlni: preseti, ekrānu izslēgšana, VCP kodu logs, iestatījumi, *Palaist kopā ar Windows*, iziet.

Noklusētie karstie taustiņi (maināmi `%APPDATA%\MonCtl\settings.ini`):

| Taustiņi | Darbība |
|---|---|
| Ctrl+Alt+PageUp / PageDown | spilgtums ±10 |
| Ctrl+Alt+M | atvērt paneli |
| Ctrl+Alt+1 / 2 | preseti „Diena” / „Nakts” |

Preseti ir vienkāršas rindas iestatījumu failā, piemēram `preset.Nakts=10:25,12:60` (VCP kods hex : vērtība). Ar „+ Saglabāt” panelī presetā saglabājas pašreizējās vērtības tiem kodiem, kas norādīti `presetCodes`.

## Komandrinda

```powershell
bin\MonCtlCli.exe list
bin\MonCtlCli.exe brightness 40
bin\MonCtlCli.exe brightness +10
bin\MonCtlCli.exe preset Nakts
bin\MonCtlCli.exe get 12
bin\MonCtlCli.exe dump
bin\MonCtlCli.exe input "HDMI 1"     # caur USB
bin\MonCtlCli.exe usb caps
```

## Drošība

- Rūpnīcas atiestatīšanas kodi (0x00–0x0A) ir **bloķēti** visur.
- Barošanu, ievadi, OSD un ražotāja kodus (0xE0–0xFF) VCP logā var rakstīt tikai pēc apstiprinājuma, bet CLI tikai ar `--force`.

## USB kanāls (ievades pārslēgšana)

Ja monitors ir pieslēgts datoram arī ar USB kabeli, MonCtl lieto LG **„HID I2C”** tiltu (`VID_043E&PID_9A39`, vendor usage page 0xFF00).
Tās ir tās pašas DDC/CI komandas, tikai pa USB. Galvenā priekšrocība: pa USB var sūtīt arī LG īpašās komandas (avots 0x50), tostarp **ievades pārslēgšanu** (VCP 0xF4).
Pa video kabeli Windows to neļauj.

- Panelī ir sadaļa **Ievade**, teknes izvēlnē ir *Ievade*, un karstos taustiņus var piešķirt ar `hotkey.input.<nosaukums>=...`.
- Ievades nosaka `settings.ini`: `input.HDMI 1=90`. Zināmās vērtības: D0=DP1, D1=DP2, D2=USB-C, 90=HDMI1, 91=HDMI2.
- Protokolu ir atšifrējuši citi: [shinyquagsire23 gist](https://gist.github.com/shinyquagsire23/f6b2adef253c6c3ab557a4852bf3abad), [Jaynik-S/LG-Monitor-Input-Switch](https://github.com/Jaynik-S/LG-Monitor-Input-Switch), [cmorche/luxpane](https://github.com/cmorche/luxpane).
  Uz 32GX850A tas ir pārbaudīts ar nolasīšanu, capabilities virkni un spilgtuma iestatīšanu. Tilts reizēm atdod sabojātas atbildes, tāpēc katra atbilde tiek pārbaudīta ar kontrolsummu un vajadzības gadījumā pieprasīta atkārtoti.
- Pārbaudīts uz 32GX850A: `D0` = DisplayPort. Ja izvēlas ievadi, kas jau ir aktīva, ekrāns uz mirkli nodziest, jo monitors no jauna sinhronizē signālu.
- Ar avotu 0x50 monitors neko neļauj nolasīt, tāpēc pašreizējo ievadi nav iespējams uzzināt. Arī 0x60 vienmēr atgriež 0.
- Otrs USB interfeiss (COM ports) visticamāk ir firmware atjaunināšanai. MonCtl tam nepieskaras.

Monitora capabilities (nolasīts pa USB):
```
vcp(02 04 05 08 10 12 14(05 08 0B) 16 18 1A 52 60(11 12 0F 10) AC AE B2 B6 C0 C6 C8 C9 D6(01 04) DF 62 8D
    F4 F5(01 02 03 04) F6(00 01 02) 4D 4E 4F 15(01 06 11 13 14 15 18 19 20 22 23 24 28 29 32 48)
    F7(00 01 02 03) F8(00 01) F9 E4 E5 E6 E7 E8 E9 EA EB EF FA(00 01) FD(00 01) FE(00 01 02) FF)
```
`15(...)` ir LG attēla režīmi. Kurš numurs atbilst kuram režīmam, vēl nav noskaidrots.

## Ja kaut kas nestrādā

- Monitora OSD izvēlnē jābūt ieslēgtam **DDC/CI**.
- LG aplikāciju vislabāk aizvērt vai atinstalēt, jo divas programmas vienlaikus uz viena DDC kanāla traucē viena otrai.
- LG monitori atbild arī uz kodiem, kurus patiesībā neatbalsta, tāpēc `dump` sarakstā būs arī „atkritumi”.

## Licence

[MIT](LICENSE). Kodu drīkst brīvi lietot, mainīt un izplatīt. Tas tiek nodots „kā ir”, bez garantijām: vadot monitoru, lieto to uz savu atbildību.
