#!/bin/sh
# Tries pre-push on made-up leaks in throwaway repositories. Nothing leaves this computer.
# The leaks are glued from pieces, or this file could not be pushed itself.
here=$(cd "$(dirname "$0")" && pwd)
all=$(mktemp -d) || exit 1
trap 'rm -rf "$all"' EXIT
tail20=abcdefghij0123456789

# A repository with an empty "GitHub" beside it, a made-up person and one pushed commit.
setup() {
  box="$all/$1"; mkdir "$box"
  git init -q --bare "$box/hub.git"
  git init -q -b main "$box/work"
  cd "$box/work" || exit 1
  git config user.name Tester
  git config user.email tester@example.com
  git config core.autocrlf false
  git config core.hooksPath "$box/work/.git/hooks"
  mkdir -p .git/hooks .git/info; cp "$here/stub" .git/hooks/pre-push; chmod +x .git/hooks/pre-push
  git remote add origin "$box/hub.git"
  export APPDATA="$box/appdata" USERNAME=vasilisa
  mkdir -p "$APPDATA/Claude/claude-code-sessions/a" chat-menu/data
  printf '{"title":"Секретный план отпуска"}' > "$APPDATA/Claude/claude-code-sessions/a/local_1.json"
  printf '{"Name":"\\u041c\\u0430\\u0440\\u0444\\u0430","Mail":"m@example.com","Projects":["Q:\\\\Work [old]\\\\First","Q:\\\\Work\\\\Hidden"],"Names":{"x":"Разбор {чужих} договоров","y":"Второй тайный разговор"}}' > chat-menu/data/menu.json
  printf '[{"id":"x","title":"Облачная тайная затея","repo":"hidden-co/secret-site"}]' > chat-menu/data/cloud.json
  printf 'chat-menu/data/\ntools/\n' > .git/info/exclude
  mkdir -p tools/git-hooks; cp "$here/pre-push" tools/git-hooks/
  echo start > a.txt; git add a.txt; git commit -qm start
  git push -q origin main 2> said || { echo "FAIL a clean first push was stopped"; cat said; exit 1; }
  rm -f said
  base=$(git rev-parse HEAD)
}

# try <reason, or pass> <what> : asks the hook about what is committed since the base, then goes back.
try() {
  echo "refs/heads/main $(git rev-parse HEAD) ${ref:-refs/heads/main} ${from:-$base}" | perl "$here/pre-push" ${to:-origin} hub 2> "$box/said"
  code=$?
  if [ "$1" = pass ]; then [ $code = 0 ]; else [ $code = 1 ] && grep -qF "  $1: " "$box/said"; fi
  result $? "$2" "wanted $1, exit code $code"
  git reset -q --hard "$base"
}
result() {
  if [ "$1" = 0 ]; then echo "ok   $2"; else echo "FAIL $2: $3"; cat "$box/said" 2> /dev/null; fi
}
# pushes <stop|pass> <what> <arguments of git push> : a real push, through the stub.
pushes() {
  want=$1; what=$2; shift 2
  if git push -q "$@" 2> "$box/said"; then got=pass; else got=stop; fi
  [ $got = "$want" ]; result $? "$what" "wanted $want, got $got"
}
line() { printf '%s\n' "$1" > b.txt; git add b.txt; git commit -qm change; }
file() { mkdir -p "$(dirname "$1")"; echo x > "$1"; git add -f "$1"; git commit -qm change; }

keys() {
  setup keys
  line "just text, git@github.com, a@example.com, noreply@anthropic.com"; try pass "ordinary text"
  line "key = sk-""ant-api03-$tail20";              try "ключ Anthropic" "Anthropic key"
  line "gh""p_$tail20$tail20";                      try "токен GitHub" "GitHub token"
  line "-----BEGIN RSA ""PRIVATE KEY-----";         try "закрытый ключ" "private key"
  line "pass""word = \"hunter2hunter2\"";           try "пароль или ключ" "password"
  line "var pass""word = @\"Hunter2Hunter2\";";     try "пароль или ключ" "C# password"
  line "pass""word = \"Pa\$\$w0rd2024\"";           try "пароль или ключ" "password with a dollar"
  line "Server=db;Pass""word=Hunter2Hunter2;";      try "пароль или ключ" "connection string"
  line "pass""word: Hunter2Hunter2";                try "пароль или ключ" "password with no quotes"
  line "API_""KEY=9f8e7d6c5b4a39281706f5e4";        try "пароль или ключ" "key with no quotes"
  line 'Icon="logo@2x.png" user@contoso.com C:\Users\You\Desktop C:\Users\...\x "apiKey": "YOUR_API_KEY" token = "needs_input"; token = cancellationToken; token = tokens12345.First()'
  try pass "ordinary code"
}

person() {
  setup person
  line "write to someone""@gmail.com";              try "почта" "mail"
  line "C:\\Users""\\someone\\x";                   try "папка пользователя" "user folder"
  line "/c/Users""/someone/x";                      try "папка пользователя" "user folder in Git Bash"
  line "local""_12345678-1234-1234";                try "id чата" "chat id"
  line "session""_01AbCdEfGh23IjKlMnOpQr";          try "id чата" "cloud chat id"
  line "ОБЛАЧНАЯ тайная ""затея";                   try "название чата" "cloud chat title"
  line "github.com/hidden-co""/secret-site";        try "репозиторий из облака" "repository of a cloud chat"
  line "hello Vasi""lisa";                          try "имя пользователя Windows" "Windows user name"
  line "привет, Мар""фа";                           try "имя из меню" "name from the menu"
  line "СЕКРЕТНЫЙ план ""отпуска";                  try "название чата" "chat title"
  line "второй тайный ""разговор";                  try "имя чата" "own chat name after one with braces"
  line "Q:/Work""/Hidden/x";                        try "папка другого проекта" "folder of another project"
  line "\"Q:\\\\Work""\\\\Hidden\\\\x\"";           try "папка другого проекта" "folder of another project in code"
  line "cd /q/Work""/Hidden";                       try "папка другого проекта" "folder of another project in Git Bash"
  line "write to someone""@gmail.com"; echo "someone""@gmail.com" > .git/info/push-allow; try pass "allowed mail"
  rm .git/info/push-allow
  line x; ref="refs/heads/мар""фа"; try "имя из меню" "branch name"; ref=
}

files() {
  setup files
  file chat-menu/data/menu2.json;                   try "личные данные меню" "menu data"
  file .env;                                        try "файл с ключами" ".env"
  file "tools/run.exe";                             try "программа или архив" "program"
  file "папка/заметка.txt";                         try pass "Russian file name"
  file "папка/key.pem";                             try "файл с ключами" "key file"
  text='не текст в UTF-8, содержимое не проверить'
  echo "gh""p_$tail20" | iconv -t UTF-16LE > u.ps1; git add u.ps1; git commit -qm x; try "$text" "UTF-16"
  printf '\357\360\350\342\345\362\n' > r.txt; git add r.txt; git commit -qm x; try "$text" "cp1251"
  printf '\211PNG\n\0\1' > shot.png; git add shot.png; git commit -qm x; pic=$(git rev-parse HEAD); try "$text" "picture nobody looked at"
  git reset -q --hard "$pic"; echo shot.png > .git/info/push-allow; try pass "allowed picture"; rm .git/info/push-allow
  printf 'b.txt binary\n' > .gitattributes; git add .gitattributes
  line "gh""p_$tail20$tail20";                      try "токен GitHub" "secret in a file marked binary"
  head -c 1200000 /dev/zero | tr '\0' 'x' > big.txt; git add big.txt; git commit -qm big; try "файл больше 1024 КБ" "large file"
}

history() {
  setup history
  line "gh""p_$tail20$tail20"; git rm -q b.txt; git commit -qm clean
  try "токен GitHub" "secret removed by the next commit"
  git checkout -q -b side; line "side"; git checkout -q main; echo m > c.txt; git add c.txt; git commit -qm main
  git merge -q --no-commit side > /dev/null 2>&1; echo "gh""p_$tail20$tail20" > d.txt; git add d.txt; git commit -qm merge; git branch -q -D side
  git config log.diffMerges off; try "токен GitHub" "secret added in a merge"; git config --unset log.diffMerges
  echo y > b.txt; git add b.txt; git commit -qm "for someone""@gmail.com"; try "почта" "mail in a commit message"
  echo y > b.txt; git add b.txt; git -c user.email="someone""@gmail.com" commit -qm change; try "почта" "mail of the author"
  git config i18n.logOutputEncoding windows-1251
  echo y > b.txt; git add b.txt; git commit -qm "для Мар""фы и Мар""фа"; try "имя из меню" "message with another output encoding"
  git config --unset i18n.logOutputEncoding
  git config log.showRoot false; git checkout -q --orphan fresh; line "gh""p_$tail20$tail20"
  from=0000000000000000000000000000000000000000; try "токен GitHub" "secret in the very first commit"; from=
  git config --unset log.showRoot
}

real() {
  setup real
  line "gh""p_$tail20$tail20"; git branch leak; git reset -q --hard "$base"
  git init -q --bare "$box/other.git"; git remote add backup "$box/other.git"; git push -q --no-verify backup leak
  pushes stop "secret already in another remote" origin leak
  mv tools/git-hooks/pre-push "$box/away"; pushes stop "branch without the check" origin leak; mv "$box/away" tools/git-hooks/pre-push
  git worktree add -q "$box/tree" -b tree 2> /dev/null; cd "$box/tree" || exit 1
  mkdir -p tools/git-hooks; cp "$here/pre-push" tools/git-hooks/
  line "привет, Мар""фа"; pushes stop "menu name from a linked worktree" origin tree
  git reset -q --hard "$base"; line "fine"; pushes pass "clean push from a linked worktree" origin tree
  cd "$box/work" || exit 1
  git commit -q --amend -m rewritten; pushes stop "rewritten history" --force origin main; git reset -q --hard "$base"
  pushes stop "deleting main" origin :main
}

groups="keys person files history real"
for group in $groups; do ($group; echo "done $group") > "$all/$group.txt" 2>&1 & done
wait
for group in $groups; do cat "$all/$group.txt"; done > "$all/report"
grep -v '^done ' "$all/report"
if [ "$(grep -c '^done ' "$all/report")" = 5 ] && ! grep -q '^FAIL' "$all/report"; then echo "All $(grep -c '^ok' "$all/report") checks work."; else echo "Some checks do not work."; exit 1; fi
