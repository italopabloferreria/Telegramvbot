#!/bin/sh
set -eu
IFS= read -r TELEGRAM_API_ID || exit 2
IFS= read -r TELEGRAM_API_HASH || exit 2
PORT="$1"
case "$PORT" in 8081|18081) ;; *) exit 2;; esac
if [ "$PORT" = 18081 ]; then
  DIR=/var/lib/polemic-bot-api/smoke
else
  DIR=/var/lib/polemic-bot-api
fi
export TELEGRAM_API_ID TELEGRAM_API_HASH
umask 077
exec /usr/bin/telegram-bot-api --local --http-ip-address=127.0.0.1 --http-port="$PORT" --verbosity=0 --dir="$DIR" --temp-dir="$DIR/tmp" </dev/null >/dev/null 2>&1
