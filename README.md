# Lucky's Price Sync

A standalone Windows system-tray companion app (`.exe`) for **Lucky's Tweaks — Price Tooltips** on World of Warcraft: Forever.

- **Zero API keys required for players** — downloads hourly secret-free `LivePrices-us.lua` / `LivePrices-eu.lua` from the public `prices` branch.
- **Optional direct Battle.net API mode** — enter your own Battle.net Client ID & Secret (stored privately in `%AppData%\LuckysPriceSync\config.json`, never inside WoW).
- **Built-in API guide** — click **Get a Free API Key** inside the app for step-by-step instructions and a direct link to the Battle.net Developer Portal.
- **CurseForge safe** — no scripts or executables live inside `Interface\AddOns\`.

## First-Time Owner Setup (GitHub)

1. Upload this folder's files to a GitHub repository named `LuckysPriceSync` (include `.github/workflows/*.yml` and `scripts/update_prices.py`).
2. In your repo, go to **Settings → Secrets and variables → Actions → New repository secret** and add:
   - `BLIZZARD_CLIENT_ID`
   - `BLIZZARD_CLIENT_SECRET`
   *(Never paste your Client Secret into any file or chat!)*
3. Open the **Actions** tab and run:
   - **Build LuckysPriceSync.exe** → download `LuckysPriceSync-win-x64` to get your ready-to-run `LuckysPriceSync.exe`.
   - **Update Public Price Feed** → generates the public `prices` branch (and refreshes hourly automatically).
4. In `LuckysPriceSync.exe`, either:
   - Leave **Public Feed** selected and paste:
     `https://raw.githubusercontent.com/<YOUR_GITHUB_USERNAME>/LuckysPriceSync/prices/`
   - Or switch to **Direct Blizzard API** to pull directly using your own key.

## Releasing to Players

Push a version tag (e.g. `v1.0.0`) and GitHub Actions will automatically attach `LuckysPriceSync.exe` to your **Releases** page.
