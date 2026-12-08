# MoadianDesk completion roadmap

Approved implementation order (December 2026):

1. **Financial operation completeness**
   - Audited editing of allocation amounts with correct invoice balance recalculation.
   - Audited editing of checks that have not entered the clearing lifecycle.
   - Keep cleared, bounced, and cancelled checks protected from ordinary edits.
2. **Live management dashboard**
   - Replace placeholder values with metrics calculated from the local database.
   - Show purchase/sales open balances, pending allocation responses, and operational indicators.
3. **Backup and restore**
   - Provide a dedicated backup/restore workspace.
   - Validate backup integrity and protect the current database before restore.
4. **Financial and invoice reports**
   - Implement filterable reports for fiscal year, quarter, person, direction, invoice and allocation status.
   - Keep system settlement balances distinct from internal registered balances.
5. **Application-wide UI completion**
   - Standardize the remaining forms, grids, filters, typography and responsive workspace layouts.
   - Add interaction feedback and subtle transitions without changing accounting behavior.
6. **Verification**
   - Add service and integration tests for each business rule.
   - Require GitHub Actions and the user's Codespaces build/test before merging each stage.
   - Validate Windows behavior with the generated artifact before merging.

## Financial editing safety rules

- An allocation cannot exceed the remaining amount of its financial transaction.
- An allocation cannot reserve or confirm more than the eligible invoice balance after other pending reservations.
- Editing a confirmed allocation applies only the amount difference to the invoice internal balance.
- Financially reversed allocations are immutable.
- Check details may be edited only while the check is pending and has no linked financial transaction.
- Once a check is cleared, bounced, or cancelled, ordinary edit is blocked; corrections must use audited lifecycle operations.
- Every successful edit records a financial event and keeps prior audit events.
