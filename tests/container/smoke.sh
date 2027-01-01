#!/usr/bin/env bash
# Checks an image from the outside: starts it, uses it like a person would, and starts it again.
#
#   ENGINE=podman tests/container/smoke.sh IMAGE
#
# Needs podman or docker, curl and git. Everything it creates is removed at the end.
set -euo pipefail

ENGINE=${ENGINE:-podman}
IMAGE=${1:?usage: smoke.sh IMAGE}
PORT=${PORT:-18080}
NAME="justgitnet-smoke-$$"
PASSWORD="smoke-$RANDOM-$RANDOM"
URL="http://127.0.0.1:$PORT"
WORK=$(mktemp -d)

cleanup() {
    status=$?
    if [ "$status" -ne 0 ]; then
        echo "FAILED. Container log:" >&2
        "$ENGINE" logs "$NAME" >&2 2>/dev/null || true
    fi
    "$ENGINE" rm -f "$NAME" "$NAME-offline" >/dev/null 2>&1 || true
    "$ENGINE" volume rm -f "$NAME" >/dev/null 2>&1 || true
    rm -rf "$WORK"
    exit "$status"
}
trap cleanup EXIT

step() { echo "== $*"; }
fail() { echo "$*" >&2; exit 1; }

wait_healthy() {
    for _ in $(seq 60); do
        if "$ENGINE" exec "$1" wget -q -O /dev/null http://127.0.0.1:8080/health 2>/dev/null; then
            return
        fi
        sleep 0.5
    done
    "$ENGINE" logs "$1" >&2 || true
    fail "$1 did not become healthy within 30 seconds"
}

start() {
    # It may call itself, which stands in for another git server below.
    "$ENGINE" run -d --name "$NAME" -v "$NAME:/data" -p "127.0.0.1:$PORT:8080" \
        -e "JustGitNet__AllowedPrivateNetworks__0=127.0.0.0/8" "$IMAGE" >/dev/null
    wait_healthy "$NAME"
}

# The machine's git settings and stored passwords stay out of this.
export GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL="$WORK/gitconfig" GIT_TERMINAL_PROMPT=0
git config --global user.name smoke
git config --global user.email smoke@example.com
git config --global init.defaultBranch main

browse() { curl -sS --fail-with-body -b "$WORK/cookies" -c "$WORK/cookies" "$@"; }
# The whole page is read first: grep stops at what it finds, and curl would fail because nobody takes the rest.
shows() { browse -o "$WORK/page" "$1" && grep -q -- "$2" "$WORK/page"; }
status() { browse -o /dev/null -w '%{http_code}' "$@"; }
token() { browse "$URL$1" | sed -n 's/.*name="__RequestVerificationToken" type="hidden" value="\([^"]*\)".*/\1/p' | head -n 1; }

step "needs no network"
"$ENGINE" run -d --name "$NAME-offline" --network none "$IMAGE" >/dev/null
wait_healthy "$NAME-offline"
"$ENGINE" rm -f "$NAME-offline" >/dev/null

step "runs as an ordinary user"
start
[ "$("$ENGINE" exec "$NAME" id -u)" = 1654 ] || fail "expected user 1654"

step "closes the data folder to others"
[ "$("$ENGINE" exec "$NAME" stat -c %a /data)" = 700 ] || fail "others can look into /data"

step "creates the first admin"
printf '%s\n%s\n' "$PASSWORD" "$PASSWORD" | "$ENGINE" exec -i "$NAME" JustGitNet admin create ali

step "logs in and creates a repository"
[ "$(status "$URL/css/site.css")" = 200 ] || fail "static files are missing"
[ "$(status "$URL/login" --data-urlencode "Username=ali" --data-urlencode "Password=$PASSWORD" \
    --data-urlencode "__RequestVerificationToken=$(token /login)")" = 302 ] || fail "login failed"
[ "$(status "$URL/repos/new" --data-urlencode "Name=proje" \
    --data-urlencode "__RequestVerificationToken=$(token /repos/new)")" = 302 ] || fail "creating a repository failed"

step "creates an access token for git"
ACCESS=$(browse "$URL/account?handler=CreateToken" --data-urlencode "name=smoke" \
    --data-urlencode "__RequestVerificationToken=$(token /account)" | grep -oE 'jgn_[A-Za-z0-9]{40}' | head -n 1)
[ -n "$ACCESS" ] || fail "no access token was created"
if git ls-remote "http://ali:$PASSWORD@127.0.0.1:$PORT/ali/proje.git" 2>/dev/null; then fail "git took the password"; fi

step "takes a push and serves a clone"
REMOTE="http://ali:$ACCESS@127.0.0.1:$PORT/ali/proje.git"
git clone -q "$REMOTE" "$WORK/first" 2>/dev/null
echo "merhaba" > "$WORK/first/oku.txt"
git -C "$WORK/first" add oku.txt
git -C "$WORK/first" commit -q -m "İlk commit"
git -C "$WORK/first" push -q origin main
shows "$URL/ali/proje" "İlk commit" || fail "the commit is not on the page"

step "refuses a push with a key in it"
echo "TOKEN=$ACCESS" > "$WORK/first/app.env"
git -C "$WORK/first" add app.env
git -C "$WORK/first" commit -q -m "Anahtar"
if git -C "$WORK/first" push -q origin main 2>"$WORK/refused"; then fail "a push with a key was accepted"; fi
grep -q "app.env, satır 1" "$WORK/refused" || fail "the refusal does not name the file"
git -C "$WORK/first" reset -q --hard origin/main

step "shows files and where their lines came from"
shows "$URL/ali/proje/files" "oku.txt" || fail "the file is not listed"
shows "$URL/ali/proje/files/oku.txt" "Bütün satırlar bu durakta bindi" || fail "the file's line does not work"
[ "$(browse "$URL/ali/proje/raw/oku.txt")" = "merhaba" ] || fail "the download is not the file"

step "shows what a merge would change"
git -C "$WORK/first" switch -q -c dev
echo "dünya" >> "$WORK/first/oku.txt"
git -C "$WORK/first" commit -q -a -m "Dev"
git -C "$WORK/first" push -q origin dev
git -C "$WORK/first" switch -q main
shows "$URL/ali/proje/merge-preview?branch=dev" "Conflict yok" || fail "the merge preview does not work"
shows "$URL/ali/proje/cherry?branch=dev" "1 commit eksik" || fail "the list of missing commits does not work"
shows "$URL/ali/proje/cherry-pick/$(git -C "$WORK/first" rev-parse dev)" "Conflict yok" || fail "the cherry-pick preview does not work"

step "refuses a push with a read-only token"
READER=$(browse "$URL/account?handler=CreateToken" --data-urlencode "name=reader" --data-urlencode "rights=read" \
    --data-urlencode "__RequestVerificationToken=$(token /account)" | grep -oE 'jgn_[A-Za-z0-9]{40}' | head -n 1)
[ -n "$READER" ] || fail "no read-only token was created"
for service in upload receive; do
    curl -s -o /dev/null -w "$service %{http_code}\n" -u "ali:$READER" "$URL/ali/proje.git/info/refs?service=git-$service-pack"
done | tr '\n' ' ' | grep -q "upload 200 receive 403" || fail "the read-only token does not read, or it writes"

step "lists a tag and packs its files"
git -C "$WORK/first" tag -a v1.0 -m "İlk sürüm" main
git -C "$WORK/first" push -q origin v1.0
shows "$URL/ali/proje/tags" "İlk sürüm" || fail "the tag is not listed"
browse -o "$WORK/v1.0.zip" "$URL/ali/proje/archive?tag=v1.0"
[ "$(head -c 2 "$WORK/v1.0.zip")" = PK ] || fail "the archive is not a zip file"

step "imports from another git server"
[ "$(status "$URL/repos/new" --data-urlencode "Name=kopya" --data-urlencode "address=http://127.0.0.1:8080/ali/proje.git" \
    --data-urlencode "username=ali" --data-urlencode "token=$ACCESS" \
    --data-urlencode "__RequestVerificationToken=$(token /repos/new)")" = 302 ] || fail "the import was not started"
for _ in $(seq 40); do browse "$URL/ali/kopya" > "$WORK/import"; grep -q "aktarılıyor" "$WORK/import" || break; sleep 0.5; done
grep -q "İlk commit" "$WORK/import" || fail "the import did not bring the commits"

step "mirrors to another git server"
[ "$(status "$URL/repos/new" --data-urlencode "Name=ayna" --data-urlencode "__RequestVerificationToken=$(token /repos/new)")" = 302 ] || fail "creating the target failed"
[ "$(status "$URL/ali/proje/settings?handler=SetMirror" --data-urlencode "address=http://127.0.0.1:8080/ali/ayna.git" \
    --data-urlencode "username=ali" --data-urlencode "token=$ACCESS" --data-urlencode "direction=both" \
    --data-urlencode "__RequestVerificationToken=$(token /ali/proje/settings)")" = 302 ] || fail "the mirror was not set up"
MIRROR="http://ali:$ACCESS@127.0.0.1:$PORT/ali/ayna.git"
for _ in $(seq 40); do [ "$(git ls-remote "$MIRROR")" = "$(git ls-remote "$REMOTE")" ] && break; sleep 0.5; done
[ "$(git ls-remote "$MIRROR")" = "$(git ls-remote "$REMOTE")" ] || fail "the mirror is not the same"

step "shows the disk and packs a repository"
browse "$URL/admin/storage" > "$WORK/storage"
grep -q "<meter" "$WORK/storage" || fail "the free space is not shown"
[ "$(status "$URL/admin/storage?handler=Maintain" --data-urlencode "repoId=1" \
    --data-urlencode "__RequestVerificationToken=$(token /admin/storage)")" = 302 ] || fail "packing was not started"
for _ in $(seq 40); do browse "$URL/admin/storage" > "$WORK/storage"; grep -q "Son sıkıştırma" "$WORK/storage" && break; sleep 0.5; done
grep -q "Son sıkıştırma" "$WORK/storage" || fail "the repository was not packed"
git ls-remote "$REMOTE" >/dev/null || fail "the packed repository cannot be read"

step "searches all branches"
shows "$URL/ali/proje/search?branch=*&q=D%C3%9CNYA" "<mark>dünya</mark>" || fail "the search does not find a word in other letters"

step "counts commits and lists files"
shows "$URL/ali/proje/stats" "En yoğun sefer" || fail "the statistics do not work"
shows "$URL/ali/proje/file-list" '"oku.txt"' || fail "the list of paths does not work"

step "archives a repository and records it"
[ "$(status "$URL/ali/kopya/settings?handler=Archive" --data-urlencode "value=true" \
    --data-urlencode "__RequestVerificationToken=$(token /ali/kopya/settings)")" = 302 ] || fail "the repository was not archived"
COPY="http://ali:$ACCESS@127.0.0.1:$PORT/ali/kopya.git"
git ls-remote "$COPY" >/dev/null || fail "the archived repository cannot be read"
if git -C "$WORK/first" push -q "$COPY" main:refs/heads/yeni 2>/dev/null; then fail "an archived repository took a push"; fi
browse "$URL/admin/log" > "$WORK/log"
grep -q "repoyu arşivledi" "$WORK/log" || fail "archiving is not in the log"
grep -q "Sunucu komutu" "$WORK/log" || fail "the command on the server is not in the log"

step "keeps everything when the container is replaced"
"$ENGINE" rm -f "$NAME" >/dev/null
start
[ "$(status "$URL/")" = 200 ] || fail "the session was lost"
git clone -q "$REMOTE" "$WORK/second"
[ "$(git -C "$WORK/first" rev-parse HEAD)" = "$(git -C "$WORK/second" rev-parse HEAD)" ] || fail "the commit was lost"

step "answers an agent"
ask() { curl -sS --fail-with-body "$URL/mcp" -H "Authorization: Bearer $1" -H "Content-Type: application/json" -d "$2"; }
READ='{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"read_file","arguments":{"repository":"ali/proje","path":"oku.txt"}}}'
ask "$ACCESS" "$READ" | grep -q 'merhaba' || fail "an agent cannot read a file"
if ask "jgn_wrong" "$READ" >/dev/null 2>&1; then fail "an agent got in without a token"; fi
shows "$URL/mcp/SKILL.md" "^name: justgitnet" || fail "the skill cannot be downloaded"

step "undoes a force push"
LOST=$(git -C "$WORK/first" rev-parse main)
git -C "$WORK/first" push -q --force origin "$(git -C "$WORK/first" commit-tree -m "Yanlış" "main^{tree}"):refs/heads/main"
browse "$URL/ali/proje/pushes" > "$WORK/pushes"
grep -q "1 commit çıktı" "$WORK/pushes" || fail "the force push is not listed"
UNDO=$(grep -oE 'name="id" value="[0-9]+"' "$WORK/pushes" | head -n 1 | grep -oE '[0-9]+')
[ "$(status "$URL/ali/proje/pushes?handler=Undo" --data-urlencode "id=$UNDO" \
    --data-urlencode "__RequestVerificationToken=$(token /ali/proje/pushes)")" = 302 ] || fail "undoing failed"
[ "$(git ls-remote "$REMOTE" refs/heads/main | cut -f 1)" = "$LOST" ] || fail "the lost commit is not back"

step "opens and merges a pull request"
git -C "$WORK/first" push -q origin main:refs/heads/hedef
NEW="$URL/ali/proje/pulls/new?branch=dev&into=hedef"
[ "$(status "$NEW" --data-urlencode "title=Dünya da gelsin" --data-urlencode "__RequestVerificationToken=$(token /account)")" = 302 ] || fail "no pull request was opened"
shows "$URL/ali/proje/pulls/1" "Conflict yok" || fail "the pull request does not say whether there is a conflict"
[ "$(status "$URL/ali/proje/pulls/1?handler=Merge" --data-urlencode "head=$(git -C "$WORK/first" rev-parse dev)" \
    --data-urlencode "way=merge" --data-urlencode "__RequestVerificationToken=$(token /account)")" = 302 ] || fail "the pull request was not merged"
git -C "$WORK/first" fetch -q origin
git -C "$WORK/first" show origin/hedef:oku.txt | grep -q "dünya" || fail "the merge did not bring the change"

step "restores a backup made while running"
"$ENGINE" exec "$NAME" JustGitNet admin backup - > "$WORK/backup.tar.gz"
"$ENGINE" rm -f "$NAME" >/dev/null
"$ENGINE" volume rm "$NAME" >/dev/null
"$ENGINE" run --rm -i -v "$NAME:/data" "$IMAGE" admin restore - < "$WORK/backup.tar.gz"
if "$ENGINE" run --rm -i -v "$NAME:/data" "$IMAGE" admin restore - < "$WORK/backup.tar.gz" 2>/dev/null; then fail "a restore overwrote data"; fi
start
git clone -q "$REMOTE" "$WORK/third"
[ "$(git -C "$WORK/first" rev-parse HEAD)" = "$(git -C "$WORK/third" rev-parse HEAD)" ] || fail "the backup lost the commit"

step "OK"
