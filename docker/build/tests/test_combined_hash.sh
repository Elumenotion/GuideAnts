#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# shellcheck source=../lib/combined-hash.sh
source "$SCRIPT_DIR/../lib/combined-hash.sh"

scratch="$(mktemp -d "${TMPDIR:-/tmp}/ga-hash.XXXXXX")"
cleanup() { rm -rf "$scratch"; }
trap cleanup EXIT

worktree_a="$scratch/GuideAnts"
worktree_b="$scratch/GuideAnts-qwen38-27b-gguf"

for root in "$worktree_a" "$worktree_b"; do
  dir="$root/docker/build/guideants-ai"
  mkdir -p "$dir"
  printf 'numpy==2.0.0\n' > "$dir/asr-requirements.txt"
  printf 'tokenizers==0.21.0\n' > "$dir/emb-requirements.txt"
done

rel_a="$(get_stable_repo_relative_path "$worktree_a/docker/build/guideants-ai/asr-requirements.txt" "$worktree_a")"
rel_b="$(get_stable_repo_relative_path "$worktree_b/docker/build/guideants-ai/asr-requirements.txt" "$worktree_b")"
[[ "$rel_a" == "docker/build/guideants-ai/asr-requirements.txt" ]]
[[ "$rel_a" == "$rel_b" ]]

hash_a="$(get_combined_hash "$worktree_a" \
  "$worktree_a/docker/build/guideants-ai/emb-requirements.txt" \
  "$worktree_a/docker/build/guideants-ai/asr-requirements.txt")"
hash_b="$(get_combined_hash "$worktree_b" \
  "$worktree_b/docker/build/guideants-ai/asr-requirements.txt" \
  "$worktree_b/docker/build/guideants-ai/emb-requirements.txt")"
[[ "$hash_a" == "$hash_b" ]]

printf 'numpy==2.0.1\n' > "$worktree_b/docker/build/guideants-ai/asr-requirements.txt"
hash_b_changed="$(get_combined_hash "$worktree_b" \
  "$worktree_b/docker/build/guideants-ai/asr-requirements.txt" \
  "$worktree_b/docker/build/guideants-ai/emb-requirements.txt")"
[[ "$hash_a" != "$hash_b_changed" ]]

printf 'nope' > "$scratch/outside.txt"
if get_combined_hash "$worktree_a" "$scratch/outside.txt" 2>/dev/null; then
  echo "files outside the repo root must not be hashed" >&2
  exit 1
fi

# Dependency image reuse. Each line of $images is "tag=input-hash-label".
images=""
docker_image_exists() { printf '%s\n' "$images" | grep -q "^$1="; }
docker() {
  local tag
  for tag in "$@"; do :; done
  printf '%s\n' "$images" | sed -n "s|^$tag=||p"
}
reuse() {
  find_reusable_deps_image 'guideants-ai-deps:cpu-new' 'guideants-ai-deps:cpu-legacy' 'newhash' cpu \
    'guideants-ai-deps:cpu-other' 'guideants-ai-deps:cpu-cache' || true
}
expect() {
  [[ "$1" == "$2" ]] || { echo "$3: expected '$2', got '$1'" >&2; exit 1; }
}

images='guideants-ai-deps:cpu-cache=oldhash'
expect "$(reuse)" '' 'a stale cache image must not be reused'
images='guideants-ai-deps:cpu-cache='
expect "$(reuse)" '' 'an unlabeled cache image must not be reused'
images='guideants-ai-deps:cpu-new=oldhash'
expect "$(reuse)" '' 'a hashed tag whose label names other inputs must not be reused'
images='guideants-ai-deps:cpu-legacy=oldhash'
expect "$(reuse)" '' 'a legacy tag whose label names other inputs must not be reused'
images='guideants-ai-deps:cpu-new=newhash'
expect "$(reuse)" 'guideants-ai-deps:cpu-new' 'a matching hashed tag is reused'
images='guideants-ai-deps:cpu-legacy='
expect "$(reuse)" 'guideants-ai-deps:cpu-legacy' 'an unlabeled legacy tag is reused'
images='guideants-ai-deps:cpu-cache=newhash'
expect "$(reuse)" 'guideants-ai-deps:cpu-cache' 'a cache image with a matching label is reused'

echo "test_combined_hash.sh: passed"
