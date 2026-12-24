# Known issues for the pilot (work item 0001)

Not fixed in the pilot; planned for the full release. "T" numbers are rows of the UI test sheet.

## Check these when you review a document
- **Many values are not read.** In a provisional test with AI off and without a licence key (29 documents, 609 values), 38% were correct, 58% missing and
  4% wrong. Receipts and scans were the weakest: most of their values must be typed in. Totals on a coloured bar were not read.
- **Purchase orders from pictures:** the letter O in a number can be read as zero (`P0-2024-778812`).
- **Passport:** the two code lines at the bottom can be read wrongly (seen on a sample). Compare the number and the dates with the picture.
- **Invoice with a discount** on a server upgraded from an earlier version: the stored invoice schema still ignores the discount, so a correct invoice
  can be refused. Use "Reset to default" on "Invoice Processing"; this also removes other changes made to that schema. A new installation is not affected.
- **Invoice whose subtotal is already printed after the discount:** the check deducts the discount again and refuses the approval. A Tenant Admin or
  Processing Supervisor can approve it with a reason.
- **Invoice without labels:** the headings "Qty" and "Rate" can be read as one column. Check quantity and rate in every row.
- **Purchase order:** the number can appear twice, as "Po number" and "PONumber".
- **Bank statements approved before this release** can still have empty amounts. Approved documents cannot be processed again; upload the file again.

## Working with the app
- After a server restart, a document can show "Processing" for about 10 minutes before it continues.
- When your session ends you are sent to the sign-in page without a message. A second browser tab asks you to sign in again.
- The classification page also offers types without a schema (General, Contract, Insurance Claim). They are refused with a message.
- The event log shows "OCR Failed" for healthy text documents, and user IDs instead of names (T111).
- Schema Designers see "Deliveries" in the menu but may not open it.
- Minimum match score: the text on the page is wrong. A score below it sends the document to review; it does not choose another schema (T087).
- The web app has no screen for "require manual review". It sends every document of a schema to review and is changed with a script or the API.
- Deleting a schema does not warn that it is in use. The schema list can show "Page 1 of 2" when everything fits on one page.
- These pages are unfinished; do not use them: document audit page, old review queue, processing status, workbench and approvals pages, extraction viewer,
  validation page, Organizations and Settings (T063, T076-T079, T119). Use Review and the document page instead.
- A field that is switched off in the classification settings is still used (T087).
- The dark theme is hard to read and is not remembered. The schema list does not fit a phone. Escape does not close the destination window.
- A damaged file from a watched folder is moved to "Processed", not to a failed folder.

## For the administrator
- **Automatic approval:** new, imported, duplicated and reset schemas start with manual review on. After an upgrade, stored schemas keep their
  setting: see "Pilot" in `DEPLOYMENT.md`.
- **Passwords, keys and tokens typed into a destination** (SFTP, REST, database) **are stored unencrypted** in the database. So are those of
  sources created through `/integrations/sources`; the SFTP, Email and REST API source pages encrypt theirs. Anyone who can read the database or a
  backup of it can read them, so restrict access to both. An Environment Variable chosen in the destination is stored encrypted.
- **Google Fonts:** the web app loads fonts from fonts.googleapis.com. If the network drops these requests silently, the first page takes about
  25 seconds. Allow the address, or make the firewall reject it instead of dropping it.
- **AI:** keep it off in the pilot. If settings were saved for OpenRouter or Custom before, the provider box is empty: choose a provider and enter the key again.
- **`Syncfusion__LicenseKey` must be set before the pilot.** Without it a banner is shown, and words of "Created with a trial version of Syncfusion"
  are written into the values read from documents: `+25,000.00 Syncfusion`, `10 of Syncfusion`. Table rows can also shift.
- The document viewer sends usage data (component, version, coded session and computer IDs) to `*.applicationinsights.azure.com`. Block the address
  if this is not wanted.
- Restore was tested on PostgreSQL, not on SQL Server. The Docker image was not built or started in these tests.

## Decisions for the full release
Accepted for the pilot: the 10-minute wait after a server stop. Still to be decided, with the recommendation:

| # | Question | Recommendation |
|---|---|---|
| 8 | One field for the purchase order number instead of "Po number" and "PONumber"? | Yes |
| 9 | May approved documents be processed again? | Yes, with a reason and a new review |
| 10 | Passport code lines that are read wrongly | Always send passports to review until the reading is fixed |
| 11 | Minimum match score: the page text and the behaviour differ | Correct the text, keep the behaviour |
| 12 | Convert saved OpenRouter and Custom AI settings? | No, enter them again |
| 13 | Order of: Deliveries menu access, session message, event log, unfinished pages, dark theme, phone layout | First the menu access, the session message and the event log |
| 14 | Restore the tests for AI retries, timeouts and cancelling that were removed with the old AI client? | Yes, before AI is turned on |

## Not tested
JPG files (T038), scanned PDFs (T040), receiving from a real mailbox (T092), AI with a real provider (T118), and separation between two
organisations (T124).
