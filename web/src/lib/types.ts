export type Role = 'Owner' | 'Dispatcher' | 'Technician' | 'Supervisor' | 'Accountant';
export type WoStatus = 'New' | 'Scheduled' | 'Assigned' | 'InProgress' | 'WaitingApproval' | 'WaitingParts' | 'WorkCompleted' | 'Closed' | 'Canceled';
export type ServiceKind = 'Maintenance' | 'Repair' | 'Installation';
export type Coverage = 'Billable' | 'Warranty' | 'Contract';
export type QuoteStatus = 'Draft' | 'Approved' | 'Accepted' | 'Rejected' | 'Superseded';
export type SnapshotStatus = 'Draft' | 'PendingSync' | 'Confirmed' | 'Rejected' | 'Superseded';
export type BillingStatus = 'Draft' | 'ReadyForReview' | 'Approved' | 'Submitted' | 'Issued' | 'NeedsReconciliation' | 'Failed' | 'Canceled';

export interface ChecklistItem { key: string; group: string; label: string; type: 'check' | 'number'; unit: string | null; required: boolean; min: number | null; max: number | null }
export interface ChecklistResult { itemKey: string; state: 'ok' | 'issue' | 'na'; value: string | null; note: string | null; version: number; by?: string | null; recordedAt: string }
export interface Material { id: string; kind: 'use' | 'return'; reversalOfId: string | null; sku: string; name: string; unit: string; quantity: number; occurredAt: string }
export interface Note { id: string; kind: string; text: string; source: string; by?: string | null; localRecordedAt: string; receivedAt: string | null }
export interface Attachment { id: string; kind: string; mime: string; size: number; sha256: string; caption: string | null; inReport: boolean; consentId?: string | null; status: 'Pending' | 'Ready' | 'Rejected' | 'Purged' | 'Local'; rejectReason: string | null; capturedAt: string }
export interface Consent { id: string; purpose: string; subjectName: string; granted: boolean; noticeVersion: string; recordedAt: string; withdrawnAt: string | null }
export interface QuoteLine { lineNo: number; kind: string; sku: string | null; description: string; unit: string; quantity: number; unitPrice: number; discountPercent: number; taxRate: number | null; amount: number }
export interface Quote {
  id: string; workOrderId: string; code: string; versionNo: number; status: QuoteStatus; discountAmount: number; subtotal: number; taxAmount: number; total: number; validUntil: string;
  paymentTerms: string | null; warrantyTerms: string | null; createdAt: string; approvedAt: string | null; decidedAt: string | null; decidedByName: string | null; taxPending: boolean; lines: QuoteLine[];
}
export interface Observation { value: string; source: { kind: string; evidenceId: string; excerpt: string; offsetMs?: number } }
export interface Draft { schemaVersion: 1; symptom: Observation | null; assetSerial: Observation | null; errorCode: Observation | null; suggestedMaterials: { description: string; source: Observation['source'] }[]; needsReview: true }
export interface Run {
  id: string; captureId: string; workOrderId: string; audioAttachmentId: string | null; imageAttachmentId: string | null; manualText: string | null; status: 'Local' | 'Queued' | 'Running' | 'NeedsReview' | 'NeedsManual' | 'Failed' | 'Reviewed'; provider: string; providerVersion: string; isFixture: boolean;
  transcript: string | null; ocrText: string | null; draft: Draft | null; warnings: string[]; createdAt: string;
}
export interface Snapshot {
  id: string; versionNo: number; status: SnapshotStatus; sha256: string; createdAt: string;
  confirmation: { decision: string; signerName: string; signerRole: string; reason: string | null; method: string; signedAt: string; receivedAt: string | null } | null;
}
export interface BillingRequest {
  id: string; workOrderId: string; status: BillingStatus; sha256: string; completedAt: string; acceptedAt: string | null; createdAt: string; approvedAt: string | null; submittedAt: string | null; submitAttempts: number;
  provider: string | null; providerRef: string | null; invoiceNumber: string | null; invoiceDate: string | null; note: string | null; version: number;
  payload: { buyer: { name: string; taxCode: string | null; address: string }; milestones: { kind: string; at: string; amount: number | null; basis: string }[]; variances: { sku: string; quoted: number; used: number }[]; quote: { code: string; versionNo: number; total: number } | null };
}
export interface Order {
  id: string; code: string; title: string; description: string | null; priority: string; sourceRef: string | null; serviceKind: ServiceKind; coverage: Coverage; status: WoStatus; waitReason: string | null;
  scheduledStart: string | null; scheduledEnd: string | null; safetyStop: boolean; safetyNote: string | null; completionSummary: string | null; completedAt: string | null; completedReceivedAt: string | null;
  cancelReason: string | null; reopenedFromId: string | null; version: number; createdAt: string; updatedAt: string;
  assignee: { id: string; name: string } | null; customer: { id: string; name: string; phone: string | null; taxCode: string | null; billingAddress: string | null }; site: { id: string; name: string; address: string; accessNote: string | null };
  asset: { id: string; code: string; qrToken: string; name: string; model: string | null; serial: string | null; coolingKw: number | null; refrigerant: string | null } | null;
  checklist: { name: string; version: number; items: ChecklistItem[] }; results: ChecklistResult[]; materials: Material[]; notes: Note[]; attachments: Attachment[]; consents: Consent[];
  visits: { id: string; startedAt: string; endedAt: string | null }[]; runs: Run[]; quotes: Quote[]; snapshots: Snapshot[]; billing: BillingRequest[]; payments: { id: string; kind: string; amount: number; receivedAt: string; note: string | null }[];
}
export interface MaterialItem { sku: string; name: string; unit: string }
export interface PriceItem { sku: string; kind: string; name: string; unit: string; price: number; taxRate: number | null }
export interface Catalog {
  materials: MaterialItem[];
  priceList?: { name: string; version: number; effectiveFrom: string; items: PriceItem[] } | null;
  customers?: { id: string; name: string; phone: string | null; taxCode: string | null; billingAddress: string | null }[];
  sites?: { id: string; customerId: string; name: string; address: string; accessNote: string | null }[];
  assets?: { id: string; siteId: string; code: string; qrToken: string; name: string; model: string | null; serial: string | null; coolingKw: number | null; refrigerant: string | null }[];
  contracts?: { id: string; customerId: string; code: string; startsOn: string; endsOn: string; scope: string }[];
  technicians?: { id: string; name: string; skills: string | null; refrigerantCertificate: string | null }[];
}
export interface OrderRow {
  id: string; code: string; title: string; priority: string; status: WoStatus; serviceKind: ServiceKind; coverage: Coverage; scheduledStart: string | null; scheduledEnd: string | null; assigneeUserId: string | null;
  safetyStop: boolean; waitReason: string | null; version: number; createdAt: string; completedAt: string | null; customer: string; site: string; asset: string | null;
}
export interface Me {
  csrf: string; user: { id: string; name: string; role: Role }; tenant: { id: string; name: string };
  features: { pdf: boolean; simulatedInvoice: boolean; ai: { speech: string; ocr: string; draft: string; fixture: boolean } };
}
export interface Identity { userId: string; name: string; role: Role; tenantId: string; tenantName: string; onlineAt: number }
