#!/bin/bash
# Times List Formats on the delayed site (server.mjs). measure.sh <App port>; token testtoken123.
# measure2.sh <port> : List Formats timings on the delayed site, 3 runs each
P=${1:-5191}; S=http://127.0.0.1:8781; H=http://localhost:8781
t() { local s=$(date +%s.%N); local out=$(curl -s -X POST -H "X-Token: testtoken123" -H "Content-Type: application/json" -d "$2" http://127.0.0.1:$P/api/formats); local e=$(date +%s.%N); printf "%-22s %6.2fs  %s\n" "$1" "$(echo "$e-$s"|bc)" "$(echo "$out" | python3 -c 'import sys,json; d=json.load(sys.stdin); print(d.get("source"), d.get("reader","-"), [f["label"]+(" %dMB"%(f["approxSizeBytes"]//1000000) if f.get("approxSizeBytes") else "") for f in d.get("formats",[])][:4], d.get("message","")[:70])')"; }
for i in 1 2 3; do
t "plain mp4" "{\"pageUrl\":\"$S/w/plain\",\"mediaUrl\":\"$S/m/moovend.mp4\",\"kind\":\"mp4\"}"
t "hls ts" "{\"pageUrl\":\"$S/w/ts\",\"mediaUrl\":\"$S/m/ts/index.m3u8\",\"kind\":\"hls\"}"
t "hls master" "{\"pageUrl\":\"$S/w/fm\",\"mediaUrl\":\"$S/m/fm/master.m3u8\",\"kind\":\"hls\"}"
t "hosting player" "{\"pageUrl\":\"$S/w/host\",\"mediaUrl\":\"$H/m/fm/master.m3u8\",\"kind\":\"hls\",\"referrer\":\"$H/\"}"
t "page only (plain)" "{\"pageUrl\":\"$S/w/plain\"}"
done
