#!/bin/sh
set -eu
cat >/etc/wsl.conf <<'EOF'
[automount]
enabled=false
mountFsTab=false
[interop]
enabled=false
appendWindowsPath=false
[user]
default=botapi
EOF
cat >/etc/onlypolemic-repositories <<'EOF'
https://dl-cdn.alpinelinux.org/alpine/edge/main
https://dl-cdn.alpinelinux.org/alpine/edge/community
https://dl-cdn.alpinelinux.org/alpine/edge/testing
EOF
/sbin/apk --no-cache --repositories-file /etc/onlypolemic-repositories add telegram-bot-api
id -u botapi >/dev/null 2>&1 || adduser -S -D -H botapi
mkdir -p /var/lib/polemic-bot-api/tmp /var/lib/polemic-bot-api/smoke/tmp
chown -R botapi /var/lib/polemic-bot-api
chmod 700 /var/lib/polemic-bot-api /var/lib/polemic-bot-api/tmp
chmod 755 /usr/local/bin/polemic-bot-api
/usr/bin/telegram-bot-api --version

