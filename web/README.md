# Web page (Download List)

React + Vite. Built into `app/DownloadManager.App/wwwroot/` (git-ignored); the App serves it.

## Build

```sh
cd web
npm install
npm run build        # or: npm run watch (rebuilds on save; reload the browser)
```

## Run

```sh
cd app/DownloadManager.App
dotnet run
```

Open `http://127.0.0.1:5179/` (port from Settings). Without a build, `/` returns 404 with a hint.

## Token

The page needs the pairing token for `/api` calls. The App injects it into `index.html`
(`<meta name="dm-token">`) when serving `/`, only for loopback Host and same-origin /
direct navigation (not for fetches from other sites or other localhost ports).
No Vite dev server: open the page through the App.
