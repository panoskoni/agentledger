# Walkthrough: the refund portal

This walkthrough runs the portal on your machine and follows two people through it: Alice files three refunds, and Bob, who approves refunds above 100 EUR, decides the largest one and settles the one whose payment is unknown. It takes about ten minutes.

The portal is a React app behind a backend for frontend (BFF). Users sign in at Duende's public demo IdentityServer; the BFF keeps their tokens on the server and calls the refund agent for them, so the browser holds nothing but a session cookie. `docs/DESIGN.md` section 19 explains the decisions.

## 1. Start everything
You need Docker and an internet connection, for the demo IdentityServer.

```powershell
git clone https://github.com/panoskoni/agentledger.git
cd agentledger
docker compose up --detach --build --wait
```

Open http://localhost:8082. The other services stay on this machine too: the refund agent on port 8080, the fake payment API on 8081, and the Aspire dashboard with the traces on http://localhost:18888.

## 2. The landing page
![The landing page with the counts of the latest refunds](images/portal-1-landing.jpg)

Nobody is signed in yet, and still the page shows how many refunds the agent handled. The BFF asks the refund agent for these counts with a client credentials token of its own client, which carries no user; the counts hold no personal data. The picture was taken after four refunds; right after the start every count is 0.

## 3. Alice signs in and files three refunds
Select **Sign in**. The browser goes to the demo IdentityServer; sign in as **alice**, password **alice**. Back in the portal, the BFF has exchanged the code for tokens and keeps them in its session; the app only learns who signed in, through `/bff/user`.

![Alice's refunds before she filed any](images/portal-2-my-refunds.jpg)

Select the example **order-1001 · 40 EUR** and **Send request**. The details page follows the run step by step, and updates itself while the run is in progress: the model reads the request, the order is looked up, and the refund is paid at once, because it is below the approval threshold of 100 EUR.

![The completed refund of order-1001 with its result](images/portal-3-refund-completed.jpg)

Go back to **My refunds**, select **order-1003 · 450 EUR** and send it. This one stops at the step `approve-refund`: the run waits, with the question for the approver and a deadline of one day. Nothing runs meanwhile; the journal holds the run, and any host can continue it once somebody decides.

![The refund of order-1003 waiting for an approval](images/portal-4-refund-waiting.jpg)

![Alice's list with one completed and one waiting refund](images/portal-5-my-refunds-list.jpg)

![Alice files the first two refunds](images/portal-alice.gif)

Back in **My refunds**, send **order-1004 · 80 EUR** as well. It is below the threshold, so the agent pays it at once, but the payment API of the demo charges this order without an answer and fails the lookups of the charge for a minute. Up to about 20 seconds after the request the agent gives up: it cannot tell whether the money moved, and a second payment could be one too many. The refund stops as **Outcome unknown** and waits for a person.

![The refund of order-1004, stopped because nobody can tell whether it was paid](images/portal-8-outcome-unknown.jpg)

Sign out from the menu with Alice's name. The portal ends its session and signs her out at the demo IdentityServer too, which then shows its own "logged out" page; go back to http://localhost:8082.

## 4. Bob approves the large refund
Sign in as **bob**, password **bob**. Bob is an approver (the compose file names his subject, `2`, in `Refunds:Approvers`), so the menu shows **Approvals**.

![Bob's approvals with Alice's refund of order-1003, and below it the unknown payment of order-1004](images/portal-6-approvals.jpg)

Approve the refund of order-1003, with a comment if you like. The decision is recorded under Bob's name from his token, never a name the browser sends. Within about 10 seconds the background resumer of the agent picks the run up, pays the refund and completes it; open it from **Details** to watch.

![The approved refund with all four steps done](images/portal-7-approved-steps.jpg)

![Bob approves the refund](images/portal-bob.gif)

Bob never sees his own refunds in **Approvals**, and the agent refuses his decision on one with 403: nobody approves a payment to themselves.

## 5. Bob settles the unknown payment
Below the refunds that wait for an approval, **Approvals** lists the **Unknown payments** with the idempotency key each was sent with. A person looks the charge up at the payment provider by that key; here the provider is the payment API on port 8081. Paste the key from the card, at least a minute after Alice sent the refund, because the API answers 503 before:

```powershell
$key = '<idempotency key>'
Invoke-RestMethod "http://localhost:8081/charges?idempotencyKey=$key"
```

Try the wrong answer first: choose **No charge was made**, give a reason and select **Settle payment**. The agent asks the payment API itself, finds the charge and refuses, with the id of the charge in its message. During the minute of silence it refuses as well, because an API that does not answer proves nothing. A refund settled as not paid ends as failed and cannot be corrected, so the agent accepts that answer only when the API lists no charge.

![The unknown payment with its idempotency key, and the refusal of "No charge was made" that names the charge](images/portal-9-settle-payment.jpg)

Then choose **I found the charge**, enter its id and settle the payment. Within about 10 seconds the run goes on with that charge and completes, and the payment API still holds exactly one charge for it. The page of the refund shows it too; while a payment is unknown, the page asks every 30 seconds.

A refund that Bob filed himself never shows up here: he may not settle it, and the demo has no other approver. File `order-1004` as Alice.

## 6. What to try next
- **Another user's refund:** while signed in as Alice, open the address of a refund Bob filed. The agent answers 404, as if it did not exist, so nobody learns which refunds exist.
- **The crash demo:** `./demo/crash-demo.ps1` crashes the agent right after a payment and shows that the refund is paid once; see the [README](../README.md#see-it-in-two-minutes).
- **The traces:** http://localhost:18888 shows each run, with a span per step and the link from a resumed run to the request that started it.
- **The API without the portal:** the refund agent accepts the access tokens that the demo IdentityServer issued to the client of the portal, `interactive.confidential`, with the scope `api`. A machine caller can file and read its own refunds:

  ```powershell
  $token = (Invoke-RestMethod -Method Post https://demo.duendesoftware.com/connect/token -Body @{ grant_type = 'client_credentials'; client_id = 'interactive.confidential'; client_secret = 'secret'; scope = 'api' }).access_token
  Invoke-RestMethod http://localhost:8080/refunds -Headers @{ Authorization = "Bearer $token" }
  ```

`docker compose down --volumes` stops everything and removes the database.
