# ARTimes

[Français](README.fr.md)

Windows companion of [Assetto Rally Times](https://assettorallytimes.com) for **Assetto Corsa Rally**.

> **In development.** The first version sends the results of multiplayer rallies to
> assettorallytimes.com.

## Getting started

Five pictures, from the key of your account to your first rally:

<details>
<summary>Show the guide</summary>

![1. Link ARTimes to your account: generate the key on the site, open Settings, paste it](docs/guide/en/artimes-getting-started-1-key.png)
![2. Find your rally on Home](docs/guide/en/artimes-getting-started-2-rally.png)
![3. Practice the rally offline before the event](docs/guide/en/artimes-getting-started-3-practice.png)
![4. On the day, capture as witness before joining the lobby](docs/guide/en/artimes-getting-started-4-witness.png)
![5. Host your own rallies](docs/guide/en/artimes-getting-started-5-host.png)

</details>

## What it does

### Home: the rallies of assettorallytimes.com

For a rally of the site, everything is done from Home. It needs the key of your account: generate
it on the site (**My account › Companion**) and paste it in **Settings**.

![Home, To host tab: the rallies of the account, a Ranked round and a draft among them; on the right, the rally picked, its start, stages, distance, class and lobby password, then its program stage by stage, with Launch, Practice offline and Copy to my library](docs/screenshots/home.png)

<sub>Demo data: made-up rallies and championship; stage, car and calendar names are the game's
own.</sub>

#### The list

- **Two tabs**: **To host**, the rallies you organise, and **I'm taking part**, the ones you
  entered. A rally shows **Ranked** with its championship round, **Draft** if it is not published
  yet, **Sent** once its results are on the site. The list refreshes every 5 minutes, or with
  **Refresh**.
- **The rally picked**: start in your time, stages and days, distance, car or class, lobby
  password (**Copy**), then the program stage by stage: day, start time, stage, length, weather
  and the service park before it. **View on site** opens its page.

#### Hosting a rally, step by step

1. **Before** creating the lobby, game closed: pick the rally and click **Launch**. ARTimes writes
   the rally into the online Rally Weekend of your save (after a backup), with its car or a car of
   its class if the one selected does not fit, restarts as administrator if needed and starts
   Live's capture.
2. Start the game and create the multiplayer lobby with the password shown: its Rally Weekend is
   already the rally. ARTimes tells the site when you open the lobby.
3. Each stage's results go to the site as soon as they are known, with the drivers' SteamIDs so
   the site recognises them. On top of Home, the rally's card shows each stage: sent ✓, over and
   on its way ↑, running ▶, to come ○.
4. The live page takes the rally's name and starts by itself; the site shows it, or ARTimes
   publishes it.
5. After the last stage, ARTimes tells the site the rally is over.

Launch or capture **before** creating or joining the lobby: the game sends each driver's SteamID,
nationality and car only when they join.

#### Taking part

![Home, I'm taking part tab: a rally of another host picked, with its class, lobby password and program, and the Capture as witness button](docs/screenshots/home-join.png)

- **Capture as witness**: the same capture as the host's, with nothing written to your save; the
  site uses it to check the host's results. Click it before joining the lobby.

#### Before the event

- **Practice offline**: writes the rally, with its car, into the offline Rally Weekend of your save
  (game closed), to drive it alone before the event. Host or participant. The site sets no
  opponents: you start first, against 10 of them at 100% skill; change them in the game.
- **Copy to my library**: keeps a rally of the site in Rallies, to change it or keep it for later.
- **Drafts**: the rallies you have not published yet on the site are listed too, marked **Draft**.
  You can practice them or copy them to your library; publish them on the site to launch them.

#### When the evening does not go as planned

- **Another weekend in the lobby**: ARTimes follows only the rally's stages, in order. If the lobby
  runs other stages, Home says so and offers **Send this weekend…**: after you confirm, that
  weekend goes as the rally's results. The site compares a Ranked with the program and puts it in
  review by an admin; a classic rally is published as it is.
- **A rally changed on the site after Launch**: until its first stage, Home offers **Write the
  weekend again** (the game must be closed); ARTimes then follows the new program. A witness
  follows it by itself, as it writes nothing.
- **A classic rally without a program** (published before its stages were chosen; never a
  Ranked): Launch writes nothing to your save, you set up the weekend in the game. ARTimes starts
  the capture and opens Live; once the rally is over, you send its results from Live, for this
  rally, and ARTimes then ends it.
- **Stop, crash, resume**: stopping ends the rally early. After a crash, ARTimes offers to resume
  it at the next start and sends again the results that could not go. If a send never goes
  through once the rally is over, **Give up the send…** on its card lets you launch another one.
- **Server down**: if the multiplayer lobby is left before the end (closed, or server lost),
  **Relaunch…** writes into your save a weekend of the stages left only (or you set it by hand
  while the game runs). Run in a new lobby, it goes to the site as the rest of the rally, with the
  stages already over. A lobby closed before the end of SS1 needs nothing: make it again with the
  same weekend, ARTimes follows it as the rally.
- **Sent**: a rally sent to its end stays listed up to 12 hours after its planned start, marked
  **Sent**. Launching it again asks first: a host's new results replace the ones on the site.

### Live: the live classification

![Live screen: the state of the capture, the stages, then the panels of the classification, the web page, Discord and the overlays](docs/screenshots/live.png)

Live reads the game's network traffic (administrator rights, no capture driver to install) and
works without an account.

In pictures: the free capture, without a rally of the site
([1. capture](docs/guide/en/artimes-free-capture-1-capture.png),
[2. share it live](docs/guide/en/artimes-free-capture-2-live.png),
[3. send the results](docs/guide/en/artimes-free-capture-3-send.png),
[4. add them to a championship](docs/guide/en/artimes-free-capture-4-championship.png)),
and the [overlays in game and in OBS](docs/guide/en/artimes-overlays.png).

- Classification stage by stage and overall, with splits, penalties, retirements (DNF penalty
  and *DNF – No Rejoin* rule) and each stage's weather.
- Stages grouped into rallies, by themselves for a game Rally Weekend.
- **Web page** on this PC and the local network, or a public `trycloudflare.com` link
  (**Publish**), with an option to hide nationalities or split times.
- **Overlays**: classification and progress as floating windows over the game (always on top,
  click-through, background opacity), or as an OBS browser source.
- **Discord**: the live link, or the results of a rally or the standings as images, through a
  channel's webhook.
- **Send to assettorallytimes**, after a preview: the results of a free weekend (not launched from
  Home), which the site files "to sort" until you pick its championship; or, while a rally without
  a program launched from Home runs, that rally's results, with its id.
- **Sessions** recorded as they are played: **Load session…** brings the board back after a crash.
  During a rally of the site, the board is the rally's: no new session, loaded session or change
  of the groups, which would send fewer stages than the site has.
- **Advanced**: results servers (`acrlt1:` keys), capture files and the activity log.

### Rallies: rally weekends written into the game

![Rallies screen: the save's Rally Weekends and the library on the left; in the editor, the rally picked, its calendar and its rules](docs/screenshots/rallies.png)

Works without an account.

- A **library** of rallies: every option of the game's Rally Weekend menus and the calendar stage
  by stage. Each rally is a file to share; **Import…** adds a friend's, and so does
  putting it in the library's folder.
- **Write** into the save: the offline or online Rally Weekend, or the Single Stage modes; the
  car too. Never while the game runs, a rally is under way in that weekend, or an anti-cheat sits
  beside the game.
- **Backups** before each write, in `SaveBackups` beside the save (the 10 newest are kept), and
  **Restore**.
- **Create on assettorallytimes**: opens the site's creation page already filled in with the
  rally; the date, the car and the drivers are chosen there.

### Settings and Help

- **Settings**: the key of your assettorallytimes account, the theme (light, dark or as Windows),
  the language (English or French), the version and the data folder. In French, the game's names
  (stages, weathers, service parks, locations, calendars, options) are in French too, where the
  community catalog has them.
- **Help**: one page, with a section per screen; the **?** next to each screen's title opens its
  section. At the bottom, links to the site's guides and to the Assetto Rally Times Discord.
- **Bug report** (Help, *If something goes wrong*): a `.zip` with the log and a summary, to send
  on the Assetto Rally Times Discord (a ticket or the help channel), or in a private message to an
  admin. If that is not enough, the admin can ask for the full report, with the Live sessions and
  the saves you tick. It goes in private only: a session holds the other drivers' SteamIDs, and IP
  addresses. ARTimes sends nothing itself.

## Install

ARTimes is a single exe, with no installer.

### 1. Download ARTimes

Download `ARTimes-win-x64.exe` from the [latest release](../../releases/latest), and put it in a
folder of your own, for instance `Documents\ARTimes`. ARTimes keeps its files beside it
(settings, rally library, Live sessions, copies of the last saves written, and `ARTimes.log`, the
log, which also keeps its four previous files of 1 MB). The five last Live sessions stay, and all
those of the last three days, up to ten; each takes tens of MB.
In a folder it cannot write, such as `Program Files`, they go to `%LocalAppData%\ARTimes`
instead; Settings → About shows which. One ARTimes is open at a time: starting it again brings
the open window forward.

To check the download, compare its SHA-256 with the one on the release page
(`Get-FileHash ARTimes-win-x64.exe` in PowerShell), or check that GitHub built it from this
repository, with the [GitHub CLI](https://cli.github.com):

```bat
gh attestation verify ARTimes-win-x64.exe --repo assettorallytimes/ARTimes
```

### Updates

Once a day, ARTimes looks on GitHub for a newer release; one shows in a green banner above the
screens, and as **Update** in the bottom bar. **Later** hides the banner until the next version (not
when the site no longer accepts yours); the bottom bar keeps it. **See what's new** or **Update**
shows the notes, then **Update and restart**: ARTimes downloads the new exe, checks it (the size
and SHA-256 GitHub gives for it, then a test start), puts it in place of the old one and opens
again in it. Nothing installs without your consent, nor during a launched rally, a capture or
while the Live page runs: finish first, then click again. In a folder ARTimes cannot write, or if
you prefer, replace the exe by hand. **Settings → About → Look for updates** turns the checks off.

### 2. First start: the .NET 10 runtime

ARTimes runs on Microsoft's **.NET 10 Desktop Runtime**, which it does not contain. It is
installed once for the whole PC; Microsoft Update can then keep it up to date.

1. Start `ARTimes-win-x64.exe`. The exe has no code signature yet, so Windows SmartScreen may say
   *Windows protected your PC*: **More info**, then **Run anyway**.
2. If the runtime is missing, a message says that .NET must be installed to run the application.
   Download and run
   [the .NET 10 Desktop Runtime installer](https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe)
   (Windows x64, latest version, from Microsoft). ARTimes cannot install it by itself: this step
   is needed once per PC.
3. Start ARTimes again.

### 3. Your key (for Home)

On assettorallytimes.com, generate a key in **My account → Companion → Generate a key** (it starts
with `acr_`) and copy it at once: the site shows it only once. Paste it in
**Settings → assettorallytimes account**. It stays encrypted for your Windows account and is never
shown again. If the Assetto Rally Times companion already has a key on this PC, **Use it** takes
that one.

### What else ARTimes uses

- **Administrator rights, for Live only.** The capture reads the game's network traffic, which
  Windows keeps for administrators. ARTimes opens without these rights; the Live screen (and
  Launch or Capture as witness on Home) restarts it with them, after the Windows prompt.
- **WebView2**, for the overlays and the Discord images: part of Windows 11 and of an up-to-date
  Windows 10. If it is missing, the overlay says so and gives the link to Microsoft's
  [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (*Evergreen*).
  Its cache goes to `%LocalAppData%\ARTimes\WebView2`, never beside the exe.
- **cloudflared**, Cloudflare's tunnel program, for **Publish** in Live (a public
  `trycloudflare.com` link to the web page). Nothing to install: when the Live screen opens,
  ARTimes downloads it from [Cloudflare's official releases](https://github.com/cloudflare/cloudflared/releases)
  into `%LocalAppData%\ARTimes`, checks Cloudflare's code signature before every start, and looks
  for a newer version at most once a month. It only runs while the page is published.

## What it sends

Without an account, nothing goes out, except what you publish yourself from Live (web page,
Discord, results server). With your account's key, ARTimes sends to assettorallytimes.com, and to
it alone:

- **a rally launched or captured as a witness**: the results of each stage. For every driver in the
  lobby: name, nationality, car, times, and SteamID and EOS IDs, which let the site recognise the
  drivers, even those without an account. The site says what it keeps of them in its privacy
  policy;
- **results sent by hand from Live** (a free weekend, or a rally without a program): the same,
  once you confirm the preview;
- **the live page**: names, times and nationalities (unless the host hides them), with no ID at
  all.

The key is encrypted for your Windows account and never appears in a log.

Other connections: GitHub (`api.github.com` once a day, and the download of an update you accept),
the download of cloudflared (above), the Cloudflare tunnel while the page is published, Discord or
a results server only when you set them up in Live, and `flagcdn.com`, from which the web page, the
overlays and the Discord images load the drivers' flags (the browser of each viewer of a published
page does too).

## For developers

### Build

Requirements: the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bat
dotnet build src\ARTimes\ARTimes.csproj
```

`publish.bat` makes a single `ARTimes.exe` in `publish\`, which needs the .NET 10 Desktop Runtime.

Build options:

- `-p:DiscordAvatarUrl=<URL>`: the logo becomes the avatar of the Discord messages. The address
  must be public and HTTPS; a release uses that of `src/ARTimes/assets/ARTimes.png` at its tag.
  Without it, the logo appears inside the message.
- `-p:SiteUrl=<URL>`: another site than assettorallytimes.com (for tests).

### Test

The tests run on any system:

```bash
dotnet test tests/ARTimes.Tests
```

On Linux, the application builds with `-p:EnableWindowsTargeting=true`, but does not run.

To try Home without the real site, `tools/FakeSite` is a local fake site that prints a test key:

```bat
dotnet run --project tools\FakeSite
dotnet build src\ARTimes\ARTimes.csproj -p:SiteUrl=http://localhost:5199
```

### Screenshots

The README screenshots (`docs/screenshots/`) are taken on Windows on made-up data only:
`tools/FakeSite --demo` serves made-up rallies, an opt-in test writes a demo folder (settings, key
of the demo site, save, library), and `tools/shoot-window.ps1` saves the window at a set size.
One command does it all, from the demo folder to the four shots (it asks for administrator rights,
which Live needs):

```bat
powershell -ExecutionPolicy Bypass -File tools\shoot-readme.ps1
```

`-Language fr -Output <folder>` takes them in French, elsewhere, so that the README's stay English;
`-Guide` adds the views of a players' guide (Settings, Practice offline, Capture as witness), each
with a `.json` beside it of where its controls are. The "Getting started" cards (`docs/guide/`,
in English and in French) are made from them; those of the free capture and the overlays are
redrawn from the Live screen.

### Release notes

`news.json` holds the players' notes of each version, newest first, in English and in French
(as many sentences in each; a test checks it). Add the next version's entry before tagging
`vX.Y.Z`: the release job stops if the tag is not its first version. The draft release shows
these sentences as its highlights, the commits since the previous tag below them, and carries
`news.json`, which the site reads from `releases/latest/download/news.json`.

### The libraries in `lib/`

`lib/ACRLiveTiming.Core` and `lib/ACRSaveManager.Core` are copies of the libraries of
[ACR Live Timing](https://github.com/FlorentDChamps/acr-live-timing) (the Live screen) and
[ACR Save Manager](https://github.com/FlorentDChamps/acr-save-manager) (the Rallies screen), which
go on as separate applications. They are never edited here: a
fix goes into their repository, then is copied again with
`python tools/sync-libs.py --live-timing <checkout> --save-manager <checkout>` (`--check`
compares). `lib/sources.json` records the commit of each copy.

## Licence

GNU General Public License, version 3 or later: see [LICENSE](LICENSE). The libraries bundled in
the exe (WebView2, ProtectedData) keep their own licences: see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

The names of stages, cars, calendars and options come from the
[Assetto Corsa Rally community catalog](https://github.com/dminotte/assetto-corsa-rally-catalog),
under CC BY 4.0.

The Assetto Rally Times logo (`src/ARTimes/assets/ARTimes.ico` and `ARTimes.png`) belongs to
Assetto Rally Times, which lets ARTimes use it. It is not covered by the GPL: a modified version
distributed under another name must replace it.

ARTimes is an unofficial fan-made tool, not affiliated with or endorsed by Kunos Simulazioni,
Supernova Games Studios or 505 Games. "Assetto Corsa" is a trademark of its respective owners,
used here only to indicate compatibility.
