#!/usr/bin/env bash
# Publishes GammonX.Lambda as a self-contained linux-x64 custom runtime and packages it
# into src/GammonX/GammonX.Lambda/bin/zip/lambda.zip (mounted by docker-compose).
set -euo pipefail

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
project_dir="$script_dir/../src/GammonX/GammonX.Lambda"
build_dir="$project_dir/bin/build-zip"
zip_dir="$project_dir/bin/zip"
zip_file="$zip_dir/lambda.zip"

cd "$project_dir"
rm -rf "$build_dir"
dotnet publish GammonX.Lambda.csproj -c Debug --self-contained true -r linux-x64 -o "$build_dir"

# the custom runtime entry point
cat > "$build_dir/bootstrap" << 'EOF'
#!/bin/sh
./GammonX.Lambda
EOF
chmod +x "$build_dir/bootstrap" "$build_dir/GammonX.Lambda"

mkdir -p "$zip_dir"
rm -f "$zip_file"

cd "$build_dir"
if command -v zip > /dev/null 2>&1; then
    zip -q -r "$zip_file" .
else
    # git bash ships without zip; fall back to python and mark entries executable,
    # because Windows file systems do not carry the unix permissions Lambda needs
    python_cmd=""
    for candidate in python3 python; do
        if command -v "$candidate" > /dev/null 2>&1 && "$candidate" -c "" > /dev/null 2>&1; then
            python_cmd="$candidate"
            break
        fi
    done

    if [ -z "$python_cmd" ]; then
        echo "error: neither 'zip' nor 'python' is available to create $zip_file" >&2
        exit 1
    fi

    "$python_cmd" - "../zip/lambda.zip" << 'EOF'
import os
import sys
import zipfile

target = sys.argv[1]
with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as archive:
    for root, _, files in os.walk("."):
        for name in files:
            path = os.path.join(root, name)
            entry = zipfile.ZipInfo.from_file(path, os.path.relpath(path, "."))
            entry.create_system = 3
            entry.external_attr = (0o100755 << 16)
            entry.compress_type = zipfile.ZIP_DEFLATED
            with open(path, "rb") as source:
                archive.writestr(entry, source.read())
EOF
fi

echo "created $zip_file"
