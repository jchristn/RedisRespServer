#!/bin/bash
# Build and push both images: Redish.Server (jchristn77/redish) and the dashboard (jchristn77/redish-ui), for
# linux/amd64 and linux/arm64/v8, tagged with the given version and latest. Usage: ./build-all.sh v1.0.0
if [ -z "$1" ]; then
  echo "Provide a tag argument for the build."
  echo "Example: ./build-all.sh v1.0.0"
  echo "Done"
  exit 1
fi

cd "$(dirname "$0")" || exit 1

echo
echo "=== Redish.Server ($1) ==="
./src/Dockerbuild.sh "$1" || { echo "Redish.Server image failed"; exit 1; }

echo
echo "=== Dashboard ($1) ==="
./dashboard/dockerbuild.sh "$1" || { echo "Dashboard image failed"; exit 1; }

echo
echo "Built and pushed jchristn77/redish:$1 and jchristn77/redish-ui:$1"
