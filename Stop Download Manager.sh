#!/bin/sh
# Linux: stops the App, as its tray icon's Quit does. Downloads in progress become Paused; resume them from the list.
settings="${SettingsPath:-${XDG_CONFIG_HOME:-$HOME/.config}/DownloadManager/settings.json}"
port=5179
token=
if [ -f "$settings" ]; then
  saved=$(grep -o '"Port"[[:space:]]*:[[:space:]]*[0-9]*' "$settings" | grep -o '[0-9]*$')
  [ -n "$saved" ] && [ "$saved" != 0 ] && port=$saved
  token=$(grep -o '"Token"[[:space:]]*:[[:space:]]*"[^"]*"' "$settings" | sed 's/.*"\([^"]*\)"$/\1/')
fi

running() { pgrep -f 'DownloadManager.App( |$)' >/dev/null; }

if ! running; then
  echo 'Download Manager is not running.'
  exit 0
fi
# The token goes to curl on stdin, so it never shows in the process list.
if [ -n "$token" ] && printf 'X-Token: %s\n' "$token" |
  curl -sf -o /dev/null --max-time 5 -X POST -H @- "http://127.0.0.1:$port/api/app/quit"; then
  i=0
  while running && [ $i -lt 20 ]; do sleep 0.5; i=$((i + 1)); done
fi
if running; then
  echo 'It did not quit when asked; stopping it.'
  pkill -f 'DownloadManager.App( |$)'
  sleep 1
fi
running && { echo 'Download Manager is still running.'; exit 1; }
echo 'Download Manager stopped.'
