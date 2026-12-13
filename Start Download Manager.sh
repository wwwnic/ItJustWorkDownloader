#!/bin/sh
# Linux: starts the App in the background (if it isn't running yet) and opens its page.
# The App shows a tray icon when yad is installed (sudo apt install yad); without it, it still runs, and
# "Stop Download Manager.sh" stops it.
dir=$(cd "$(dirname "$0")" && pwd)
app_dir="$dir/app/DownloadManager.App"
exe="$app_dir/bin/Release/net10.0/DownloadManager.App"
settings="${SettingsPath:-${XDG_CONFIG_HOME:-$HOME/.config}/DownloadManager/settings.json}"

port=5179
if [ -f "$settings" ]; then
  saved=$(grep -o '"Port"[[:space:]]*:[[:space:]]*[0-9]*' "$settings" | grep -o '[0-9]*$')
  [ -n "$saved" ] && [ "$saved" != 0 ] && port=$saved
fi
url="http://127.0.0.1:$port/"

answers() { curl -sf -o /dev/null --max-time 3 "${url}panel"; }
open_page() { xdg-open "$url" >/dev/null 2>&1 || echo "Open $url in your browser."; }

if answers; then
  echo 'Download Manager is already running. Opening its page...'
  open_page
  exit 0
fi
if [ ! -x "$exe" ]; then
  echo 'The App is not built yet. Run this first, in the "app" folder:'
  echo '  dotnet build DownloadManager.slnx -c Release'
  exit 1
fi

echo 'Starting Download Manager...'
# Its own session: it keeps running when this terminal closes.
(cd "$app_dir" && setsid "$exe" --StartedBy=launcher >/dev/null 2>&1 </dev/null &)
i=0
while [ $i -lt 40 ]; do
  if answers; then open_page; exit 0; fi
  sleep 0.5
  i=$((i + 1))
done
echo "Download Manager did not start on $url"
start_error="$(dirname "$settings")/start-error.txt"
[ -f "$start_error" ] && cat "$start_error"
echo "Its log: $(dirname "$settings")/logs/app.log"
exit 1
