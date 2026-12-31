#!/bin/sh
# Sends a command to a DEBUG build of the installer running on an Android device/emulator and prints the reply.
#   tools/lemon-debug.sh <serial> state
#   tools/lemon-debug.sh <serial> patch com.some.game
# Commands: state, apps, tab <apps|permissions|patcher>, select <pkg>, patch <pkg> [depsZip], restore <pkg>,
#           patchfile <apkPath>, refresh. Replies are logcat lines tagged LemonDebug (also in Logs/installer.log).
# Patch/restore replies arrive when the session ends; follow them with: adb -s <serial> logcat -s LemonDebug:I
set -e
SERIAL="$1"; shift
ADB="${ADB:-adb}"
export MSYS_NO_PATHCONV=1
"$ADB" -s "$SERIAL" logcat -c
# The inner single quotes keep multi-word commands as one extra when adb shell re-splits the line.
"$ADB" -s "$SERIAL" shell am broadcast \
  -n com.lavagang.melonloader.installer/com.lavagang.melonloader.installer.DebugCommandReceiver \
  --es cmd "'$*'" > /dev/null
sleep 2
"$ADB" -s "$SERIAL" logcat -d -s LemonDebug:I | grep -v '^---------'
