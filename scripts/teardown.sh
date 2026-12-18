#!/usr/bin/env bash
# Deletes a HookLedger environment: the resource group and its soft-deleted Key Vault.
# Usage: ./scripts/teardown.sh <resource-group>
set -euo pipefail

rg="${1:?Usage: teardown.sh <resource-group>}"

if ! az group show -n "$rg" >/dev/null 2>&1; then
  echo "Resource group $rg not found." >&2
  exit 1
fi

vaults=$(az keyvault list -g "$rg" --query "[].{name:name, location:location}" -o tsv)

echo "This deletes resource group $rg and everything in it."
read -r -p "Type the resource group name to confirm: " answer
[ "$answer" = "$rg" ] || { echo "Cancelled."; exit 1; }

az group delete -n "$rg" --yes

# Key Vault keeps deleted vaults for the soft-delete period; purge so the name is free again.
while IFS=$'\t' read -r name location; do
  [ -n "$name" ] || continue
  echo "Purging Key Vault $name"
  az keyvault purge -n "$name" -l "$location"
done <<< "$vaults"

echo "Done."
