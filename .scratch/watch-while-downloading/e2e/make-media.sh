#!/bin/sh
# Builds the test media for run.mjs: one 60 s clip (picture + 440 Hz sound) in five shapes.
#   sh make-media.sh <dir>
set -e
D=${1:-/home/claude/e2e-ww/media}
mkdir -p "$D" && cd "$D"
q="-v error -y"
ffmpeg $q -f lavfi -i testsrc2=size=1280x720:rate=30 -f lavfi -i sine=frequency=440:sample_rate=48000 -t 60 \
  -c:v libx264 -preset veryfast -b:v 1500k -g 60 -keyint_min 60 -sc_threshold 0 -pix_fmt yuv420p -c:a aac -b:a 128k src.mp4
# 1. plain MP4 with its index (moov) at the end, as many sites serve it
cp src.mp4 moovend.mp4
# 2. HLS, MPEG-TS segments
mkdir -p ts && ffmpeg $q -i src.mp4 -c copy -f hls -hls_time 4 -hls_playlist_type vod -hls_segment_filename 'ts/s%03d.ts' ts/index.m3u8
# 3. HLS, fMP4, picture and sound as separate playlists (sound is an audio rendition)
mkdir -p fm/v fm/a
ffmpeg $q -i src.mp4 -map 0:v -c copy -f hls -hls_time 4 -hls_playlist_type vod -hls_segment_type fmp4 \
  -hls_fmp4_init_filename init.mp4 -hls_segment_filename 'fm/v/s%03d.m4s' fm/v/index.m3u8
ffmpeg $q -i src.mp4 -map 0:a -c copy -f hls -hls_time 4 -hls_playlist_type vod -hls_segment_type fmp4 \
  -hls_fmp4_init_filename init.mp4 -hls_segment_filename 'fm/a/s%03d.m4s' fm/a/index.m3u8
cat > fm/master.m3u8 <<M3U
#EXTM3U
#EXT-X-VERSION:7
#EXT-X-INDEPENDENT-SEGMENTS
#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aud",NAME="English",LANGUAGE="en",DEFAULT=YES,AUTOSELECT=YES,URI="a/index.m3u8"
#EXT-X-STREAM-INF:BANDWIDTH=1800000,RESOLUTION=1280x720,CODECS="avc1.64001f,mp4a.40.2",AUDIO="aud"
v/index.m3u8
M3U
# 4. HLS, AES-128
mkdir -p enc && head -c 16 /dev/urandom > enc/key.bin
printf 'key.bin\n%s/enc/key.bin\n' "$D" > enc/keyinfo
ffmpeg $q -i src.mp4 -c copy -f hls -hls_time 4 -hls_playlist_type vod -hls_key_info_file enc/keyinfo \
  -hls_segment_filename 'enc/s%03d.ts' enc/index.m3u8
# 5. DASH, picture and sound as separate adaptation sets
mkdir -p dash && ffmpeg $q -i src.mp4 -map 0:v -map 0:a -c copy -f dash -seg_duration 4 -use_template 1 -use_timeline 0 \
  -adaptation_sets 'id=0,streams=v id=1,streams=a' -init_seg_name 'init-$RepresentationID$.m4s' \
  -media_seg_name 'chunk-$RepresentationID$-$Number%05d$.m4s' dash/manifest.mpd
ls -la "$D" && du -sh "$D"/*
