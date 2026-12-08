namespace MoadianDesk.Core.Entities;

public enum InvoiceDirection { Purchase = 1, Sales = 2 }
public enum PersonRoleType { Customer = 1, Supplier = 2 }
public enum PersonIdentifierType { NationalId = 1, LegalNationalId = 2, EconomicCode = 3, Other = 99 }
public enum PersonKind { Individual = 1, LegalEntity = 2, Unknown = 3 }
public enum ImportDirection { Purchase = 1, Sales = 2 }
public enum ImportBatchStatus { Processing = 1, PreviewReady = 2, Confirmed = 3, Cancelled = 4, Failed = 5 }
public enum ImportRowOutcome { New = 1, Updated = 2, Unchanged = 3, Ignored = 4, Invalid = 5 }

public enum FinancialTransactionDirection { Payment = 1, Receipt = 2 }
public enum FinancialTransactionMethod { Check = 1, Setoff = 2, BankTransfer = 3, LetterOfCredit = 4 }
public enum CheckDirection { Received = 1, Issued = 2 }
public enum CheckStatus { Pending = 1, Cleared = 2, Bounced = 3, Cancelled = 4 }
public enum FinancialEventType { Created = 1, Cleared = 2, Bounced = 3, Reversed = 4, AllocationCreated = 5, AllocationReversed = 6, Updated = 7, AllocationStatusChanged = 8 }
public enum AllocationSystemStatus { Pending = 1, Confirmed = 2, Rejected = 3, NoResponse = 4 }
