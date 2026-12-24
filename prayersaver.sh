#!/bin/sh
# Opens PrayerSaver.html full screen when a Mac or Linux desktop is idle, and closes it on any key or mouse movement.
#
#   sh prayersaver.sh install [minutes]   start with every login and open after this idle time (default 5)
#   sh prayersaver.sh uninstall           remove it again
#   sh prayersaver.sh now                 open it right away
#
# Run install again after editing PrayerSaver.html or to change the minutes.
set -u
here=$(cd "$(dirname "$0")" && pwd)
label=prayersaver
mac=; [ "$(uname)" = Darwin ] && mac=1

# Over SSH or on a text console the browser has no screen to open on, so take the desktop's from the systemd user session.
[ "$mac${DISPLAY:-}${WAYLAND_DISPLAY:-}" ] ||
  export $(systemctl --user show-environment 2>/dev/null | grep -E '^(DISPLAY|WAYLAND_DISPLAY|XAUTHORITY|XDG_CURRENT_DESKTOP|XDG_SESSION_TYPE)=') >/dev/null

# The installed copy lives here: macOS keeps background scripts out of Documents, and snap browsers cannot read hidden folders.
if [ $mac ]; then
  dir="$HOME/Library/Application Support/PrayerSaver"; agent="$HOME/Library/LaunchAgents/$label.plist"
else
  dir="$HOME/PrayerSaver-idle"; agent="${XDG_CONFIG_HOME:-$HOME/.config}/autostart/$label.desktop"
fi

die() { echo "$*" >&2; exit 1; }
dbus() { gdbus call --session --dest "$1" --object-path "$2" --method "$3" ${4:-} 2>/dev/null; }

# Milliseconds since the last key press or mouse movement; empty when the desktop does not tell.
idle() {
  if [ $mac ]; then ioreg -c IOHIDSystem -r -d 1 | awk '/"HIDIdleTime"/ { printf "%d", $NF / 1000000; exit }'
  else
    ms=$(dbus org.gnome.Mutter.IdleMonitor /org/gnome/Mutter/IdleMonitor/Core org.gnome.Mutter.IdleMonitor.GetIdletime | sed 's/.* //; s/[^0-9]//g')
    # XWayland does not see all input, so xprintidle is only right on X11.
    [ -z "$ms" ] && [ -z "${WAYLAND_DISPLAY:-}" ] && ms=$(xprintidle 2>/dev/null)
    echo "$ms"
  fi
}

# True while a video or call keeps the screen on, or the screen is locked.
busy() {
  if [ $mac ]; then
    pmset -g assertions | grep -Eq '^ *PreventUserIdleDisplaySleep +1' || ioreg -n Root -d1 | grep -q '"CGSSessionScreenIsLocked"=Yes'
  else
    dbus org.gnome.SessionManager /org/gnome/SessionManager org.gnome.SessionManager.IsInhibited 8 | grep -q true ||
      dbus org.gnome.ScreenSaver /org/gnome/ScreenSaver org.gnome.ScreenSaver.GetActive | grep -q true
  fi
}

browser() {
  for exe in google-chrome google-chrome-stable chromium chromium-browser microsoft-edge brave-browser firefox; do
    command -v $exe && return
  done
}

# Shows a page above everything on the main screen, black on the others. Browsers on macOS sometimes ignore a request for full screen.
mac_window() {
  exec osascript -l JavaScript - "$1" <<'EOF'
ObjC.import("Cocoa"); ObjC.import("WebKit");
function run([url]) {
  const app = $.NSApplication.sharedApplication, screens = $.NSScreen.screens;
  app.setActivationPolicy($.NSApplicationActivationPolicyAccessory);
  for (let i = 0; i < screens.count; i++) {
    const w = $.NSWindow.alloc.initWithContentRectStyleMaskBackingDefer(screens.objectAtIndex(i).frame, 0, $.NSBackingStoreBuffered, false);
    w.level = 1000; // screen saver level, above the Dock and menu bar
    w.collectionBehavior = $.NSWindowCollectionBehaviorCanJoinAllSpaces | $.NSWindowCollectionBehaviorFullScreenAuxiliary;
    w.backgroundColor = $.NSColor.blackColor;
    if (i === 0) {
      const web = $.WKWebView.alloc.initWithFrameConfiguration(w.contentView.bounds, $.WKWebViewConfiguration.alloc.init);
      const file = $.NSURL.URLWithString(url);
      web.loadFileURLAllowingReadAccessToURL(file, file);
      w.contentView = web;
    }
    w.orderFrontRegardless;
  }
  app.activateIgnoringOtherApps(true); // so the key that closes it is not typed into another app
  $.NSCursor.setHiddenUntilMouseMoves(true);
  app.run;
}
EOF
}

# Opens the page and waits for input. On Linux the browser gets its own profile, so your open windows and tabs are not touched.
show() {
  exe=; [ $mac ] || exe=$(browser); [ -n "$mac$exe" ] || die "No supported browser found (Chrome, Chromium, Edge, Brave or Firefox)."
  url="file://$(echo "$1/PrayerSaver.html" | sed 's/%/%25/g; s/ /%20/g; s/#/%23/g')#saver"
  case $exe in
    '') mac_window "$url" & ;;
    *firefox)
      mkdir -p "$dir/firefox"
      printf 'user_pref("%s", %s);\n' browser.aboutwelcome.enabled false browser.shell.checkDefaultBrowser false \
        datareporting.policy.dataSubmissionEnabled false browser.sessionstore.resume_from_crash false dom.allow_scripts_to_close_windows true termsofuse.bypassNotification true > "$dir/firefox/user.js"
      "$exe" --no-remote --profile "$dir/firefox" --kiosk "$url" >/dev/null 2>&1 & ;;
    *)
      mkdir -p "$dir"
      "$exe" --user-data-dir="$dir/chrome" --no-first-run --no-default-browser-check --hide-crash-restore-bubble \
        --password-store=basic --disable-background-mode --kiosk "$url" >/dev/null 2>&1 & ;;
  esac
  pid=$!
  trap 'kill $pid 2>/dev/null' EXIT
  trap 'exit' INT TERM HUP
  # On Linux the page closes itself on input, because the idle time there can also drop when nobody is back.
  [ $mac ] || wait $pid
  last=$(idle)
  while kill -0 $pid 2>/dev/null; do
    sleep 0.3
    t=$(idle)
    [ "${t:-0}" -lt "${last:-0}" ] && break # the idle time went down: someone is back
    last=$t
  done
  kill $pid 2>/dev/null; wait $pid 2>/dev/null
  trap - EXIT INT TERM HUP
}

stop() {
  if [ $mac ]; then launchctl bootout "gui/$(id -u)/$label" 2>/dev/null
  else pkill -f "$dir/prayersaver.sh run"; fi
}

case ${1:-} in
  install)
    min=${2:-5}
    case $min in *[!0-9]*|''|0*) die "Minutes must be a whole number, 1 or more." ;; esac
    [ -f "$here/PrayerSaver.html" ] || die "PrayerSaver.html must be in the same folder as this script."
    [ "$here" != "$dir" ] || die "Run the original script, not the installed copy."
    [ -n "$mac$(browser)" ] || die "No supported browser found (Chrome, Chromium, Edge, Brave or Firefox)."
    [ -n "$(idle)" ] || die "This desktop does not report idle time. GNOME works as is; other desktops need an X11 session and the xprintidle package."
    stop
    mkdir -p "$dir" "$(dirname "$agent")" && cp "$here/PrayerSaver.html" "$here/prayersaver.sh" "$dir/" || exit 1
    if [ $mac ]; then
      cat > "$agent" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>Label</key><string>$label</string>
  <key>ProgramArguments</key><array><string>/bin/sh</string><string>$dir/prayersaver.sh</string><string>run</string><string>$min</string></array>
  <key>RunAtLoad</key><true/>
  <key>KeepAlive</key><true/>
  <key>ProcessType</key><string>Interactive</string>
</dict></plist>
EOF
      n=0; until launchctl bootstrap "gui/$(id -u)" "$agent" 2>/dev/null; do # the old copy may still be stopping
        n=$((n + 1)); [ $n -lt 10 ] || die "macOS did not accept the login item $agent"; sleep 0.5
      done
    else
      printf '[Desktop Entry]\nType=Application\nName=PrayerSaver\nExec=sh "%s" run %s\n' "$dir/prayersaver.sh" "$min" > "$agent"
      nohup sh "$dir/prayersaver.sh" run "$min" >/dev/null 2>&1 &
    fi
    echo "PrayerSaver opens after $min min without input."
    # GNOME blanks (and may lock) the screen after idle-delay seconds, 0 = never. busy() then keeps PrayerSaver closed.
    case $mac${XDG_CURRENT_DESKTOP:-} in *GNOME*)
      blank=$(gsettings get org.gnome.desktop.session idle-delay 2>/dev/null | sed 's/.* //')
      if [ "${blank:-0}" -gt 0 ] && [ "$blank" -le $((min * 60)) ]; then
        echo "WARNING: GNOME blanks the screen after $blank seconds, so PrayerSaver will never open. To blank (and lock) later, run:"
        echo "  gsettings set org.gnome.desktop.session idle-delay $((min * 60 + 600))"
      fi ;;
    esac ;;
  uninstall)
    stop
    rm -f "$agent" "$dir/PrayerSaver.html" "$dir/prayersaver.sh"
    rm -rf "$dir/chrome" "$dir/firefox"
    rmdir "$dir" 2>/dev/null
    echo "PrayerSaver no longer opens by itself." ;;
  now) show "$here" ;;
  run)
    limit=$((${2:-5} * 60000))
    while sleep 5; do
      t=$(idle)
      if [ "${t:-0}" -ge $limit ] && ! busy; then
        show "$dir"
        # If the browser closed by itself, wait for input before opening it again.
        while t=$(idle); [ "${t:-0}" -ge $limit ]; do sleep 5; done
      fi
    done ;;
  *) sed -n '2,8s/^# \{0,1\}//p' "$0"; exit 1 ;;
esac
