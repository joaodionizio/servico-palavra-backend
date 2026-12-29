#!/bin/zsh
set -eu
root=${0:A:h:h:h}
runtime=/private/tmp/sp3451-runtime
test -f "$runtime/.entrega-3451"
test "$(cat "$runtime/.entrega-3451")" = "entrega-3.4.5.1"
python3 "$root/tools/benchmark/entrega-3451-lab.py" clean
ids=($(docker ps -aq))
if (( ${#ids} )); then
  sources=$(docker inspect --format '{{range .Mounts}}{{println .Source}}{{end}}' $ids)
  if print -r -- "$sources" | grep -F "$runtime" >/dev/null; then
    print -u2 'O diretório temporário ainda está montado em um contêiner.'
    exit 1
  fi
fi
rm -rf "$runtime"
