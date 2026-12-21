#!/usr/bin/env bash
# Makes build/setup/"GST Billing Setup.exe": the program (built for the online email service) plus this business's pictures
# from the logo folder (logo.png, emblem.png, splash.png, when present). It holds no secrets and no database.
# The service address and its public receipt key come from INVOXIFY_EMAIL_SERVICE_URL / INVOXIFY_EMAIL_RECEIPT_KEY, or else
# from local-service/secrets.env (PUBLIC_RECEIPT_KEY) with the default address below.
cd "$(dirname "$0")/.." && . build/env.sh
export INVOXIFY_EMAIL_SERVICE_URL="${INVOXIFY_EMAIL_SERVICE_URL:-https://invoxify-otp.onrender.com/}"
if [ -z "$INVOXIFY_EMAIL_RECEIPT_KEY" ] && [ -f local-service/secrets.env ]; then
  export INVOXIFY_EMAIL_RECEIPT_KEY="$(sed -n 's/^PUBLIC_RECEIPT_KEY=//p' local-service/secrets.env | tr -d '\r')"
fi
[ -n "$INVOXIFY_EMAIL_RECEIPT_KEY" ] || { echo "No public receipt key: set INVOXIFY_EMAIL_RECEIPT_KEY."; exit 1; }
bash build/publish.sh || exit 1
[ -f build/publish/GstBilling.exe ] || { echo "The program was not built."; exit 1; }
mkdir -p build/setup-work build/setup
python -I - "$PWD/build/publish" "$PWD/logo" "$PWD/build/setup-work/payload.zip" <<'PY'
import os, sys, zipfile
program, logo, out = sys.argv[1:4]
with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as z:
    for name in sorted(os.listdir(program)):
        path = os.path.join(program, name)
        if os.path.isfile(path): z.write(path, name)
    for name in ('logo.png', 'emblem.png', 'splash.png'):
        path = os.path.join(logo, name)
        if os.path.isfile(path): z.write(path, 'logo/' + name); print('  with', 'logo/' + name)
print('  payload', round(os.path.getsize(out) / 1048576), 'MB')
PY
dotnet publish installer/GstBilling.Setup -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none \
  -p:PayloadZip="$(cygpath -w "$PWD/build/setup-work/payload.zip")" -o build/setup -v q 2>&1 | grep -E "error|warn" | sort -u | cut -c1-300
ls -la "build/setup/GST Billing Setup.exe" && rm -rf build/setup-work
