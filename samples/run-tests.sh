#!/bin/bash
# Uploads the test files to the "incoming" container. Each upload starts the workflow through Event Grid.
# 1. Run database/test-prepare.sql   2. Run this script   3. Run database/test-verify.sql
set -e
cd "$(dirname "$0")"

KEY=$(az storage account keys list -g rg-se4458-a3 -n stse4458reg --query "[0].value" -o tsv)

upload() {
  echo "Uploading $1"
  AZURE_STORAGE_KEY="$KEY" az storage blob upload --account-name stse4458reg --container-name incoming \
    --file "$1.json" --name "$1.json" --overwrite --only-show-errors --output none
}

upload T1-valid-registration
echo "Waiting 60 s so T1 finishes before its duplicates (T11) are uploaded..."
sleep 60

for f in T2a-inactive-student T2b-unknown-student T2c-invalid-request T3-outstanding-tuition \
         T4-prerequisite-not-met T5-section-full T6-multiple-courses T7-timetable-conflict \
         T8-credit-limit T9-temporary-failure T10-permanent-failure \
         T11a-duplicate-same-id T11b-duplicate-new-id E1-notification-failure; do
  upload "$f"
done

echo "Last seat: two students at the same time"
upload E2a-last-seat &
upload E2b-last-seat &
wait

echo "Waiting 90 s for the retries to finish..."
sleep 90
echo "Done. Now run database/test-verify.sql in the Query editor."
