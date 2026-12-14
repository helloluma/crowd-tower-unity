#!/bin/sh
# Double-click to open Crowd Tower (the Unity version). The page loads its files over a local address, so it needs this tiny server running.
cd "$(dirname "$0")" || exit 1
[ -f Build/web/index.html ] || { echo "Nothing is built yet. Double-click build.command first."; exit 1; }
URL=http://127.0.0.1:4175/
# no-cache: after a rebuild the browser must ask again for every file, or it can run old code against new data
python3 -c "
import functools, http.server
class Fresh(http.server.SimpleHTTPRequestHandler):
    def end_headers(self):
        self.send_header('Cache-Control', 'no-cache')
        super().end_headers()
    def log_message(self, *a): pass
http.server.ThreadingHTTPServer(('127.0.0.1', 4175), functools.partial(Fresh, directory='Build/web')).serve_forever()" 2>/dev/null &
# Open the page only once it is Crowd Tower that answers: another program may already hold the port.
for try in 1 2 3 4 5 6 7 8 9 10; do
  if curl -s --max-time 2 "$URL" | grep -q 'id="scene"'; then
    # wall.command sets WALL: full screen in its own Chrome window (Command Q leaves it), or the default browser when Chrome is not there
    if [ -n "$WALL" ]; then open -na "Google Chrome" --args --kiosk --no-first-run --user-data-dir="$HOME/Library/Application Support/Crowd Tower Wall" "$URL?wall" 2>/dev/null || open "$URL?wall"
    else open "$URL"; fi
    wait; exit
  fi
  sleep 0.3
done
echo "Port 4175 is in use by something else. Close that program and double-click again."
kill $! 2>/dev/null
