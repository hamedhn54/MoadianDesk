namespace MoadianDesk.Core.Entities;

public enum InvoiceDirection { Purchase = 1, Sales = 2 }
public enum PersonRoleType { Customer = 1, Supplier = 2 }
public enum PersonIdentifierType { NationalId = 1, LegalNationalId = 2, EconomicCode = 3, Other = 99 }
public enum PersonKind { Individual = 1, LegalEntity = 2, Unknown = 3 }
public enum ImportDirection { Purchase = 1, Sales = 2 }
public enum ImportBatchStatus { Processing = 1, PreviewReady = 2, Confirmed = 3, Cancelled = 4, Failed = 5 }
public enum ImportRowOutcome { New = 1, Updated = 2, Unchanged = 3, Ignored = 4, Invalid = 5 }
