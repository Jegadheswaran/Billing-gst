#!/usr/bin/env bash
# Makes the program folder, which carries its own .NET runtime. Output goes to the folder given, default build/publish.
cd "$(dirname "$0")/.." && . build/env.sh
OUT="${1:-build/publish}"
# The Invoxify email service is built in when INVOXIFY_EMAIL_SERVICE_URL and INVOXIFY_EMAIL_RECEIPT_KEY (its public key) are set.
EMAIL=(); [ -n "$INVOXIFY_EMAIL_SERVICE_URL" ] && EMAIL+=("-p:InvoxifyEmailServiceUrl=$INVOXIFY_EMAIL_SERVICE_URL"); [ -n "$INVOXIFY_EMAIL_RECEIPT_KEY" ] && EMAIL+=("-p:InvoxifyEmailReceiptKey=$INVOXIFY_EMAIL_RECEIPT_KEY")
# Never replace a program folder while that program is open: its files are in use.
if powershell -NoProfile -Command "if (Get-Process GstBilling -ErrorAction SilentlyContinue | Where-Object { \$_.Path -like '*$(basename "$OUT")\GstBilling.exe' }) { exit 1 }"; then :; else echo "GST Billing is open from $OUT. Close it, then publish again."; exit 1; fi
 [ -d "$OUT" ] && [ -f "$OUT/GstBilling.exe" ] && rm -r "$OUT"
dotnet publish src/Billing.App -c Release -r win-x64 --self-contained true -p:DebugType=none -o "$OUT" "${EMAIL[@]}" -v q 2>&1 | grep -E "error|warn" | sort -u | cut -c1-300
[ -f "$OUT/GstBilling.exe" ] && du -sh "$OUT" && ls "$OUT" | wc -l
