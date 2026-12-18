# Azure setup

The Bicep and the pipeline are in the repo, but the Azure side has to be done
once, by the subscription owner. After these steps, every green CI run on
`main` deploys to dev by itself.

Everything below runs in **Azure Cloud Shell (Bash)** at <https://shell.azure.com>,
which is already signed in, so nothing has to be installed. It takes about
20 minutes the first time.

## 1. A subscription

Use **Azure for Students** (no card needed, comes with credit) or the
**Azure free account**. The Azure SQL free offer used here does not work on
"Azure for Students Starter", so pick the full Azure for Students offer.

```bash
az account show --query "{name:name, id:id, tenant:tenantId}" -o table
```

If you have more than one subscription, pick the right one first:
`az account set --subscription "<name or id>"`.

## 2. A budget alert

Portal: **Cost Management > Budgets > Add**. Scope: the subscription.
Amount: **$1** a month. Alerts at **50%** and **100%** of actual cost, sent
to your email. The design stays inside free allowances, so any alert means
something is wrong. (An Azure for Students subscription stops when its credit
runs out instead of charging a card; the alert still tells you early.)

## 3. Providers and the resource group

```bash
for ns in Microsoft.App Microsoft.OperationalInsights Microsoft.Insights Microsoft.Sql \
          Microsoft.KeyVault Microsoft.Storage Microsoft.ManagedIdentity; do
  az provider register --namespace "$ns"
done

LOCATION=westeurope            # any region that has Container Apps; pick one near you
RG=rg-hookledger-dev
az group create -n "$RG" -l "$LOCATION" --tags app=hookledger env=dev
```

Registration runs in the background; it is usually done within a few minutes.
Check with `az provider show -n Microsoft.App --query registrationState -o tsv`.

## 4. An identity for GitHub Actions (OIDC, no password)

GitHub Actions signs in with a short-lived token that Azure trusts for this
repository only, so no Azure secret is ever stored in GitHub.

```bash
REPO=oluwa20/hookledger
SUB_ID=$(az account show --query id -o tsv)
TENANT_ID=$(az account show --query tenantId -o tsv)

APP_ID=$(az ad app create --display-name github-hookledger --query appId -o tsv)
az ad sp create --id "$APP_ID"

# Trust the dev deploy job and the what-if job on pull requests.
az ad app federated-credential create --id "$APP_ID" --parameters "{
  \"name\": \"hookledger-env-dev\",
  \"issuer\": \"https://token.actions.githubusercontent.com\",
  \"subject\": \"repo:$REPO:environment:dev\",
  \"audiences\": [\"api://AzureADTokenExchange\"]
}"
az ad app federated-credential create --id "$APP_ID" --parameters "{
  \"name\": \"hookledger-pull-requests\",
  \"issuer\": \"https://token.actions.githubusercontent.com\",
  \"subject\": \"repo:$REPO:pull_request\",
  \"audiences\": [\"api://AzureADTokenExchange\"]
}"

# Least privilege: create resources in this one resource group, and grant roles
# to the app's managed identity there. Nothing at subscription level.
RG_ID=$(az group show -n "$RG" --query id -o tsv)
az role assignment create --assignee "$APP_ID" --role Contributor --scope "$RG_ID"
az role assignment create --assignee "$APP_ID" \
  --role "Role Based Access Control Administrator" --scope "$RG_ID"

echo "AZURE_CLIENT_ID=$APP_ID"
echo "AZURE_TENANT_ID=$TENANT_ID"
echo "AZURE_SUBSCRIPTION_ID=$SUB_ID"
echo "AZURE_RESOURCE_GROUP=$RG"
```

Keep the four values it prints for step 6. They are identifiers, not secrets.

## 5. Make the images public

Container Apps pulls the images from GitHub Container Registry without a
password, so both packages must be public. On GitHub: your profile >
**Packages** > `hookledger-api` > **Package settings** > **Change visibility** >
Public. Do the same for `hookledger-worker`.

## 6. GitHub variables and secrets

In the repository: **Settings > Environments > New environment**, name it
`dev`. In it, add three **environment secrets**:

| Secret | Value |
| --- | --- |
| `STRIPE_WEBHOOK_SECRET` | The `whsec_...` signing secret of the Stripe test-mode endpoint (step 8). Until then, any random string. |
| `LEMONSQUEEZY_WEBHOOK_SECRET` | Your Lemon Squeezy webhook secret, or any random string if you don't use it. |
| `ADMIN_API_KEY` | A long random string, e.g. from `openssl rand -hex 32`. |

Then **Settings > Secrets and variables > Actions > Variables**, and add the
four **repository variables** from step 4: `AZURE_CLIENT_ID`,
`AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_RESOURCE_GROUP`.

## 7. First deploy

**Actions > Deploy > Run workflow** on `main`. It deploys the Bicep, runs the
migration job, then sends a signed test event and waits until the ledger shows
it as paid. The run summary prints the API address.

If the first run fails on a Key Vault or Storage permission, run it again.
New role assignments can take a few minutes to apply in Azure.

From then on, every push to `main` that passes CI deploys by itself, and every
pull request that touches `infra/` gets a what-if comment.

## 8. Point a real test webhook at it

Stripe dashboard in **test mode** > Developers > Webhooks > Add endpoint:
`<API address>/webhooks/stripe`, events `charge.succeeded`,
`charge.refunded`, `charge.dispute.created`. Copy its signing secret into
the `STRIPE_WEBHOOK_SECRET` environment secret and run Deploy again. Then
send a test event from Stripe and look it up:

```bash
curl -H "X-Admin-Key: <your key>" "<API address>/admin/events?status=applied"
```

The first request after a quiet spell is slow: the app scales from zero and
the free database wakes from auto-pause, which can take up to a minute.

## Tearing it down

```bash
./scripts/teardown.sh rg-hookledger-dev
```

It deletes the resource group and purges the soft-deleted Key Vault, so
nothing is left running or reserved.

## What it creates

| Resource | Size | Why it stays free or close to it |
| --- | --- | --- |
| Container Apps environment, API and worker | Consumption, 0.25 vCPU | Both scale to zero; the worker wakes on queue messages |
| Container Apps job (migrations) | Manual trigger | Runs only during a deploy |
| Azure SQL Database | Serverless free offer | Auto-pauses after idle time; stops rather than bills when the free limit is used |
| Storage account (queue) | Standard LRS | Pennies at this volume; shared keys turned off |
| Key Vault | Standard | A few secret reads per restart |
| Log Analytics and Application Insights | Pay as you go | Daily cap of 0.1 GB |
| User-assigned managed identity | | Signs in to SQL, the queue and Key Vault with no passwords |
