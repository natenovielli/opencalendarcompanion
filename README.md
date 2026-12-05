# Open Calendar Companion and Open People Companion

Tiny Windows apps that you pin to your taskbar. Click **Open Calendar Companion** to see your Microsoft 365 calendar and join meetings with one click, without opening Outlook. Click **Open People Companion** to find people, see their contact details, and explore your org chart.

They are unofficial, open-source, read-only stand-ins for the Microsoft 365 "Calendar" and "People" companion apps, built to look and feel like them.

**This is an independent project. It is not a Microsoft product and is not affiliated with, endorsed by, or supported by Microsoft.**

## Screenshots

The People org chart and a person's contact card. All screenshots use fictional demo data.

<img src="docs/people-org.png" alt="Open People Companion showing a navigable org chart" width="300"> <img src="docs/people-profile.png" alt="Open People Companion showing a contact card with Teams, email, and meeting actions" width="300">

## Why this exists

The Microsoft 365 Calendar companion was one of my favorite little apps. It sat on the taskbar, opened instantly, showed my day in color, and had a Join button right where I needed it, all without loading the whole of Outlook. Microsoft is [retiring the Microsoft 365 companion apps](https://learn.microsoft.com/microsoft-365-apps/companions/companion-app-retirement) (People, Files, and Calendar), and they stop working on **December 16, 2026**.

This project is an homage to that fantastic app: a small, faithful, open-source take on it, so the people who loved it have somewhere to go. It is made with love and appreciation for everyone who worked so hard on the Microsoft 365 companion apps. Thank you for building them.

## Install

1. Download `OpenCompanion-v0.2.0-win-x64.zip` (or `win-arm64`) from [Releases](https://github.com/shanselman/opencalendarcompanion/releases/latest).
2. Unzip it to a permanent, writable folder, for example `%LOCALAPPDATA%\Programs\OpenCompanion`, and run `OpenCalendarCompanion.exe` and/or `OpenPeopleCompanion.exe`. Each is one portable, self-contained file: no installer, no admin rights, no .NET install. Keep both executables together in the same folder.
3. While each is running, right-click its taskbar button and choose **Pin to taskbar**.

Each app checks GitHub for a new version a few seconds after it starts, and asks before updating. Both exes ship in the same zip, so updating from either app updates both files in that folder; running companion apps close for the update, then the app that started it reopens. You can also choose **Check for updates...** from the tray menu. When upgrading manually from Calendar v0.1.x, exit the running apps and extract the new ZIP over your existing Calendar folder to keep its pinned shortcut working.

## Features

- **Pin it to the taskbar.** Clicking its taskbar button opens the calendar right above that button; click again (or click away) to tuck it away. The tray icon and **Ctrl+Alt+C** work too, reopening on the last monitor used.
- **Day view**: a color-coded timeline that uses your Outlook category colors. It shows a now line, overlapping meetings side by side, and tentative meetings hatched.
- **Agenda view**: an upcoming list grouped by day.
- **Show or hide all-day events** from the **...** menu. They're shown by default; hiding them also removes them from search and the week strip's busy-day dots.
- **Week strip** with dots on busy days, a month picker, and Today, plus keyboard navigation (arrow keys, `t` for today, `Esc`). The **...** menu can start weeks on Monday and show ISO week numbers; the default is Sunday without numbers, and switching back to Sunday turns the numbers off.
- **Join** buttons for Teams, Zoom, Webex, Google Meet, and other online-meeting links.
- **Search** across subject, location, organizer, and body preview.
- **Hover over an event** to see its full subject, time, location, and organizer.
- **Right-click an event** to join it, copy the meeting link, open it in Outlook or Teams, or email the organizer.
- **Dock as a sidebar** on the left or right edge, always visible or auto-hidden, from the sidebar button or the **...** menu. Drag the inner edge to resize.
- Follows the Windows light or dark theme. Options to start with Windows (quietly, in the background) and to switch accounts.
- Closing its taskbar window, or **Exit** from the tray menu, quits the app.

Read-only by design. Creating or editing events opens Outlook on the web by default. The **...** menu can switch this to Outlook Classic, which opens the matching appointment directly (if it can't find it, the event opens on the web instead), or to Teams when the Teams app is installed.

**Keep open** in the **...** menu turns the popup into a normal window: it stays open when you click away, and you can drag it by its header to keep your calendar on a second monitor.

## People features

- **Top**: the people you work with most, ranked by Outlook, with photos.
- **In your current meeting**: while you're in a meeting, a card at the top of **Top** shows who's in it. Click it to see everyone.
- **Search** your organization's directory and your contacts.
- **Recent**: people from your meetings over the last three weeks.
- **Favorites**: star anyone; favorites are kept on this PC.
- **My org** and every person's card: who they report to, all the way up, their direct reports, and who they work with. Click anyone to keep exploring.
- Org charts fill in as they load. Three manager levels load first; **Show full org chain** loads the rest. Back and Alt+Left return to the previous person.
- **Chat**, **Call**, **Email**, and **Meet** buttons open Teams, your mail app, or Outlook on the web. There's no built-in chat; these are deep links.
- **Right-click a person** for the same actions, plus Copy email and Add to favorites. **Ctrl+Alt+P** opens it from anywhere.

The org chart comes from Microsoft Graph using an access token obtained through Outlook on the web. There is no separate app registration or consent prompt, but access still depends on your organization's policies and the permissions available in that session.

## How it works

There's no app registration and no admin consent. It uses the same sign-in you already have in your browser:

1. A hidden WebView2 window loads Outlook on the web (`outlook.office.com`). Windows single sign-on (your work account on this PC) usually signs you in silently. If it can't, the sign-in window appears once.
2. The app reads the access token that Outlook on the web sends with its own requests. The token is kept **in memory only**: it is never logged or written to disk, and it is refreshed as needed. The authentication WebView is created on demand and disposed after acquisition, cancellation, or timeout, instead of keeping a blank browser running. Calendar has no idle WebView; browser processes briefly return for sign-in and token refresh. People still needs its separate UI WebView.
3. That token is used to call the Outlook REST `calendarview` endpoint. Calendar displays the results in a native **WinUI 3** window, with Fluent controls, a native date picker and menus, keyboard navigation, system light/dark and high-contrast support, and an acrylic backdrop. Only authentication uses WebView2; the Calendar interface does not render HTML or JavaScript. People continues to use its existing HTML/CSS/JS interface in a second WebView2.

Calendar's preferences (view, event opener, week start, all-day visibility, Keep open, and sidebar) are saved in `HKCU\Software\OpenCalendarCompanion`. Existing sign-in state is reused; browser-local UI preferences from the previous Calendar interface are not imported.

The WebView2 profile (cookies, sign-in state) is stored in `%LOCALAPPDATA%\OpenCalendarCompanion` (or `%LOCALAPPDATA%\OpenPeopleCompanion`). **Sign in...** in the tray menu brings the sign-in window back. **Switch account** clears the profile and signs in again.

### Caveats

- **Unofficial.** It depends on how Outlook on the web behaves today. If Microsoft changes that, the app may stop working until it's updated.
- Your organization's policies still apply. If you can't use Outlook on the web in Edge, this won't work either.
- Some sign-in or Conditional Access scenarios may not complete promptly. The app shows sign-in when silent sign-in stalls, and reports when a requested service's token cannot be obtained.
- People photos load asynchronously; some people may have no photo. Recent people can take longer to load than Top or Search.

## Requirements

- Windows 10 version 2004 (build 19041) or later, or Windows 11
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (preinstalled on Windows 11)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) to build (release builds include .NET and the Windows App SDK, so running them needs no separate runtime install)

## Build and run

```powershell
dotnet run --project src\OpenCalendarCompanion
dotnet run --project src\OpenPeopleCompanion
```

Shared code (tray, popup contract, sign-in, updates) lives in `src\Companion.Core`. Calendar owns its WinUI window and native taskbar integration; People retains the shared WebView popup. Run the regression tests with `dotnet test OpenCalendarCompanion.slnx`.

The popup opens when the app starts. Pass `--background` to start with only the tray icon (that's what **Start with Windows** uses). Starting the app again opens the popup of the running instance.

To build the same single-file exe as a release:

```powershell
dotnet publish src\OpenCalendarCompanion -c Release -r win-x64 --self-contained
```

### Releases and signing

[`build.yml`](.github/workflows/build.yml) runs when a `v*` tag is pushed (for example `git tag vX.Y.Z && git push origin vX.Y.Z`). It uses GitVersion for the version, publishes self-contained x64 and ARM64 exes for both apps, signs them with Azure Trusted Signing, and attaches zips to a GitHub release. Each zip includes both executables, the README, and the MIT license. Those zips are what the in-app updater downloads. [`ci.yml`](.github/workflows/ci.yml) builds every push and pull request.

Signing runs only when `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`, `AZURE_TENANT_ID`, and `AZURE_SUBSCRIPTION_ID` are all set; otherwise the release is built unsigned. The optional repository variables `SIGNING_ENDPOINT`, `SIGNING_ACCOUNT`, and `SIGNING_PROFILE` override the Trusted Signing endpoint, account, and certificate profile.

### Developing the UI

Calendar uses XAML and C# in `src\OpenCalendarCompanion\CalendarWindow.xaml` and its code-behind files. `CalendarLayout.cs` contains the testable appointment layout and filtering logic. The WinUI and Windows SDK build tools are restored through NuGet; Visual Studio is not required for command-line builds.

Run an isolated native Calendar preview with fictional appointments (no Microsoft 365 data requests):

```powershell
dotnet run --project src\OpenCalendarCompanion -- --demo
```

The preview uses a separate single-instance ID, WebView profile, and preference key, and disables updates. It can run alongside the regular Calendar.

People's UI remains plain HTML, CSS, and JavaScript with no build step. Open it in a browser with built-in demo data:

```
src/OpenPeopleCompanion/wwwroot/index.html?demo
```

Environment variables for debugging:

| Variable | Effect |
|---|---|
| `OCC_DEVTOOLS=1` | Enables WebView2 DevTools (F12) in the People popup |
| `OCC_PIN=1` | Keeps the popup open when it loses focus, and skips the automatic update check |

## License

[MIT](LICENSE). This software is provided **as is, without warranty of any kind, express or implied**. See the license for details.
