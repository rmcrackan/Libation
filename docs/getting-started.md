# Getting started

## Installation

Download the [latest version of Libation](https://github.com/rmcrackan/Libation/releases)

### Which version? Chardonnay vs Classic

Nearly 100% of the difference is look and feel -- it's a matter of preference.

**Chardonnay** has an updated look and will work and look the same on Windows, Mac, and Linux.

**Classic** is Windows only. It has an older look because it's built with older, duller, and more mature technology. This tech has built into it better support for things like accessibility for screen readers.

### Platform-specific instructions

- Windows

**Recommended:** run the `*-setup.exe` installer for your variant (Chardonnay or Classic). Installers use a per-user folder under `%LocalAppData%` and do not require admin rights.

| Variant | Default install folder |
|---------|------------------------|
| Chardonnay | `%LocalAppData%\Libation` |
| Classic | `%LocalAppData%\Libation-Classic` |

Do not install to `Program Files`. Read-only install folders break configuration and in-app updates (see [Troubleshooting](/docs/advanced/troubleshoot#windows-program-files-upgrade)).

**Portable (advanced):** download the `.zip` instead, extract to a folder you can write to, and run `Libation.exe` from that folder. Zips are also what the in-app updater uses when you choose to upgrade from inside Libation. Extract to a normal local path, not inside OneDrive or another synced folder - see [Troubleshooting](/docs/advanced/troubleshoot#windows-cloud-sync-install).

Chardonnay is available for x64 and arm64. Classic is x64 only.

Requires 64-bit Windows 10 or later. Older versions of Windows are not supported.

> [!WARNING] Smart App Control blocks Libation
> Libation's Windows builds are not code-signed, so Windows may warn that they are unsafe. If **Smart App Control** is turned on it blocks Libation outright, and Windows offers no way to allow a single app through. See [Troubleshooting](/docs/advanced/troubleshoot#windows-smart-app-control-and-in-app-upgrades).

- [Linux](./installation/linux.md) (if you use **Snap**, read the [Snap](./installation/linux.md#snap) section after each refresh so `appsettings.json` and `LibationFiles` stay on the same revision)
- [MacOS](./installation/mac.md)

## Pre-release updates (alphas, betas, and release candidates) {#pre-release-updates}

By default, Libation only checks for stable releases. Starting in **14.3.0-rc.1**, you can opt into pre-release builds (alphas, betas, and release candidates) from inside the app.

### Why pre-releases exist
Pre-releases let you get urgent fixes—such as responses to Audible API or DRM changes—before a full stable release has finished testing. Because they are still being tested, they are off by default.

> [!NOTE]
> **Upgrading from 14.2.5 or earlier:** The pre-release checkbox does not exist in `14.2.5` or older versions. To move from `14.2.5` to a release candidate, [download and install it manually](https://github.com/rmcrackan/Libation/releases/tag/v14.3.0-rc.2) first (or check the [Releases page](https://github.com/rmcrackan/Libation/releases) for the latest `Pre-release` tag). Once you are on `14.3.0-rc.1` or newer, the checkbox is available for future pre-releases.

### How to check for pre-releases

- **One-off check (stay on stable afterward):** Open **About...**, check **Include pre-releases**, and click **Check for Upgrade**. This checks for the latest pre-release once without changing your Settings, so you will automatically move to the next stable release when it ships without continuing on future alphas/betas.
- **Ongoing pre-release updates:** Open **Settings -> Important**, check **Include pre-releases when checking for Libation updates**, and save. Libation will then include pre-releases in startup checks (if **Check for new Libation versions at startup** is enabled) and in **About... -> Check for Upgrade**.

If an in-app upgrade fails on Windows or is unavailable on Linux, see [Windows `Program Files` upgrades](/docs/advanced/troubleshoot#windows-program-files-upgrade) or [Linux in-app upgrades](/docs/advanced/troubleshoot#linux-in-app-upgrade).

### What's new in 14.3.0 release candidates
Upgrading from `14.2.5` (or earlier) to `14.3.0-rc.*` enables:
- **Automatic recovery from Audible `CustomerThrottled` / obsolete device registration errors:** Instead of failing downloads or requiring you to delete and re-add accounts, Libation detects obsolete registration throttling, switches your profile to Android + Widevine, preserves all accounts and marketplaces, prompts for a fresh sign-in, and clears stalled download deferrals automatically.
- **Updated Audible authentication:** Adds support for Audible's newer Bearer token authentication with automatic fallback to legacy tokens when needed.
- **Pre-release update channel:** Adds **Include pre-releases when checking for Libation updates** (including `libationcli version --check-for-upgrade` support).
- **Clearer download error reporting and platform fixes:** Surfaces real failure causes (such as a full disk) instead of generic download errors, explains `audible://` browser sign-in links, and fixes Linux Wayland blank sign-in windows.

> [!WARNING]
> **Downgrading back to 14.2.5 or earlier:** Pre-releases record `-rc.X` version tags in your database, which older versions fail to parse (`FormatException`). If you ever downgrade from a pre-release back to `14.2.5`, see [Library fails to load after downgrading from a pre-release](/docs/advanced/troubleshoot#library-fails-to-load-after-downgrading-from-a-pre-release-formatexception).

## Create Accounts

Create your account(s):

![Create your accounts, menu](images/v40_accounts.png)

![Choose your account locales](images/v40_locales.png)

::: tip Pre-Amazon accounts
Most people use a normal region and their Audible **email**. If your account predates Amazon and still signs in with a **username**, choose a **pre-amazon** locale and put that username in the Audible email/login field.
:::

### Account Settings Columns

The Accounts table in **Settings > Accounts** contains the following options for each account:

- **Scan**: When checked, this account will be automatically included whenever you run a library scan.
- **Signed in?**: Indicates authentication status:
  - **Checked (full checkmark):** Signed in with modern credentials (both ADP request signing and Bearer authorization tokens, using the latest Android device registration profile).
  - **Indeterminate (dash or half-checked):** Signed in with legacy credentials (valid tokens such as ADP request signatures or an older device registration). Libation continues using these legacy credentials without forcing a re-login until challenged by Audible.
  - **Unchecked (empty):** Not signed in, or marked for fresh authentication. If you need to refresh your credentials or device registration without deleting your account or losing your additional marketplaces, simply uncheck **Signed in?** and click **Save**. Libation preserves all your account settings and prompts you for a fresh sign-in on your next scan or download.
- **Marketplaces**: Lets you scan and import titles from secondary Audible marketplaces associated with this account (see below).
- **Delete (`x`)**: Removes the account from Libation. (Your downloaded audiobooks and library database are preserved).

### Titles bought from another country

Audible keeps a **separate library for each marketplace**. If you have ever changed your Amazon address to another country to buy a title that was not sold in your own - a common way to get around region-locked titles - that title stayed in that country's library. Scanning your usual marketplace will never find it, and nothing in Libation will suggest it is missing.

The **Marketplaces** button on each account row checks the other marketplaces for you. Your existing credentials work in all of them, so there is no second login: Libation asks each one how many titles it holds, and you tick the ones to include. From then on a scan of that account covers every marketplace you ticked, all in one go.

The button becomes available once the account has signed in, so scan your library once first.

## Import Your Library

Be default, Libation will periodically scan the accounts you added above with a checkbox next to them. Nothing for you to do. You can also scan manually.

Select Import > Scan Library:

![Import step 1](images/Import1.png)

Or if you have multiple accounts, you'll get to choose whether to scan all accounts or just the ones you select:

![Import which accounts](images/v40_import.png)

If this is a new installation, or you're scanning an account you haven't scanned before, you'll be prompted to enter your password for the Audible account.

![Login password](images/alt-login1.png)

Enter the password and click Submit. Audible will prompt you with a CAPTCHA image.

![Login captcha](images/alt-login2.png)

Enter the CAPTCHA answer characters and click Submit. If all has gone well, Libation will start scanning the account.

In rare instances, the Captcha image/response will fail in an endless loop. If this happens, delete the problem account, and then click Save. Re-add the account and click Save again. Now try to scan the account again. This time, instead of typing your password, click the link that says "Or click here". This will open the Audible External Login dialog shown below.

![Login alternative setup](images/alt-login3.png)

You can either copy the URL shown and paste it into your browser or launch the browser directly by clicking Launch in Browser. Audible will display its standard login page. Login, including answering the CAPTCHA on the next page. In some cases, you might have to approve the login from the email account associated with that login, but once the login is successful, you'll see an error message.

![Login alternative login result](images/alt-login4.png)

This actually means you've successfully logged in. Copy the entire URL shown in your browser and return to Libation. Paste that URL into the text box at the bottom of the Audible External Login window and click Submit.

You'll see this window while it's scanning:

![Import step 2](images/Import2.png)

Success! We see how many new titles are imported:

![Import step 3](images/Import3.png)

## Download Your Books — DRM-free!

Automatically download some or all of your audible books. This shows you how much of your library is not yet downloaded and decrypted:

The stoplights will tell you a title's status:

- Green: downloaded and decrypted
- Yellow: downloaded but still encrypted with DRM
- Red: download pending
- PDF icon without arrow: downloaded
- PDF with arrow: download pending
- Orange plus badge in the upper-right corner: an Audible Plus title rather than one you purchased

Or hover over the button to see the status.

::: tip Downloading a big Plus library
Audible may temporarily deny licenses if you download a lot of Audible Plus titles at once. If that describes your library, consider a [daily download limit](/docs/features/daily-download-limit) before you start.
:::

![Liberate book step 1](images/LiberateBook1.png)

Select Liberate > Begin Book Backups

You can also click on the stop light to download only that title and its PDF

![Liberate book step 2](images/LiberateBook2.png)

First the original book with DRM is downloaded

![Liberate book step 3](images/LiberateBook3.png)

Then it's decrypted so you can use it on any device you choose. The very first time you decrypt a book, this step will take a while. Every other book will go much faster. The first time, Libation has to figure out the special decryption key which allows your personal books to be unlocked.

![Liberate book step 4](images/LiberateBook4.png)

And voila! If you have multiple books not yet liberated, Libation will automatically move on to the next.

![Liberate book step 5](images/LiberateBook5.png)

The Audible id must be somewhere in the book's file or folder name for Libation to detect your downloaded book.

## Download PDF Attachments

For books which include PDF downloads, Libation can download these for you as well and will attempt to store them with the book. "Book backup" will already download an available PDF. This additional option is useful when Audible adds a PDF to your book after you've already backed it up.

Select Liberate > Begin PDF Backups

![PDF download step 2](images/PdfDownload2.png)

The downloads work just like with books, only with no additional decryption needed.

![PDF download step 3](images/PdfDownload3.png)

## Details of Downloaded Files

![Post download](images/PostDownload.png)

When you set up Libation, you'll specify a Books directory. Libation looks inside that directory and all subdirectories to look for files or folders with each library book's audible id. This way, organization is completely up to you. When you download + decrypt a book, you get several files

- .m4b: your audiobook in m4b format. This is the most pure version of your audiobook and retains the highest quality. Now that it's decrypted, you can play it on any audio player and put it on any device. If you'd like, you can also use 3rd party tools to turn it into an mp3. The freedom to do what you want with your files was the original inspiration for Libation.
- .cue: this is a file which logs where chapter breaks occur. Many tools are able to use this if you want to split your book into files along chapter lines.

## Export Your Library

![Export](images/Export.png)

Export your library to Excel, CSV, or JSON

## I Still Need Help

[You can open an issue here](https://github.com/rmcrackan/Libation/issues) for bug reports, feature requests, or specialized help.

## Dolby Atmos / spatial audio

> [!NOTE]
> Libation no longer downloads spatial (Atmos) audiobooks as of version 13.1.3. For highest **stereo** quality, see [Spatial Audio & DRM](./advanced/spatial-audio.md).
