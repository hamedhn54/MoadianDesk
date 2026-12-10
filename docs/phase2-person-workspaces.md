# Phase 2 — Person workspaces

## Identity and roles

- A real-world person/company is stored once in `Persons`.
- Purchase imports assign the `Supplier` role; sales imports assign the `Customer` role.
- Importing the same national identifier from both directions must reuse the same person identity and retain both roles.
- Customer and supplier lists are independent role-filtered views. No manual person/role creation or inactive state is provided.
- Shared identity fields remain on the common person record; financial records remain linked to that identity and are displayed through the selected role.

## Role-specific workspace

Each role opens in its own workspace:

1. Overview
2. Invoices
3. Financial operations
4. Allocations
5. History and events

The customer workspace is scoped to sales invoices and receipts; the supplier workspace is scoped to purchase invoices and payments. Receivable/payable are never netted.

## Balances

- Internal balance is the sum of eligible invoice `InternalBalanceRial`; only confirmed allocations affect this value under the existing financial rules.
- System balance is derived from imported invoice system settlement balance, with the existing 10% VAT display calculation.
- Rejected, voided, awaiting-response, and otherwise ineligible invoices are excluded from operational balances.
- Both balances are displayed in separate expandable cards.

## Lists and navigation

- Customer and supplier lists support a compact table and an alternative card view.
- Search, balance filter, and fiscal-year cutoff are shared between the two views.
- Double-clicking a person opens the matching role workspace.
- Clicking the person name in an invoice header opens the matching role workspace.
- Double-clicking an invoice in a person workspace opens its invoice workspace.

## History and deletion safety

Person identities and their financial history are retained. The application does not physically delete people or their role records from the operational database. This protects invoice links, payment history, check history, allocations, and audit trails. Inactive or duplicate records must be resolved through controlled data workflows rather than destructive deletion.

No database migration is required for this phase.
