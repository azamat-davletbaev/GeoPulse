#!/usr/bin/env bash
# Скачивает веса ONNX cross-encoder реранкера RAG в ./models/reranker/
# (INT8 Xenova/ms-marco-MiniLM-L-6-v2 ~23 МБ + vocab.txt). Каталог ./models
# монтируется в контейнер webapi как ./models:/app/models:ro (docker-compose*.yml)
# и в git не хранится (.gitignore: /models/). Если файлов нет, реранкер безопасно
# отключается (IsAvailable=false) и поиск работает по стандартному Qdrant TopK.
#
# Использование: scripts/download-reranker.sh
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEST="${REPO_ROOT}/models/reranker"
BASE_URL="https://huggingface.co/Xenova/ms-marco-MiniLM-L-6-v2/resolve/main"

mkdir -p "${DEST}"

download() {
  local url="$1"
  local target="$2"
  if [ -f "${target}" ] && [ -s "${target}" ]; then
    echo "Уже существует: ${target}"
    return 0
  fi
  echo "Скачиваю ${url} -> ${target}"
  local tmp="${target}.tmp"
  if command -v curl >/dev/null 2>&1; then
    curl -fL --retry 3 --retry-delay 5 -o "${tmp}" "${url}"
  elif command -v wget >/dev/null 2>&1; then
    wget -O "${tmp}" "${url}"
  else
    echo "Нужен curl или wget" >&2
    exit 1
  fi
  mv "${tmp}" "${target}"
}

download "${BASE_URL}/vocab.txt" "${DEST}/vocab.txt"
# Квантованная INT8-модель (~23 МБ) экономит RAM/CPU на VPS; кладём как model.onnx.
download "${BASE_URL}/onnx/model_quantized.onnx" "${DEST}/model.onnx"

echo "Готово: ${DEST}/model.onnx ($(du -h "${DEST}/model.onnx" | cut -f1)) и ${DEST}/vocab.txt"
