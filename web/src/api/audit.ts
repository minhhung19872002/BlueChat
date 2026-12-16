import { config } from "../config";
import { request } from "./client";

export interface AuditRow {
  id: number; occurredAt: string; action: string; result: number; userId: string | null; actor: string | null; ip: string | null;
  entity: string | null; entityId: string | null; oldValue: string | null; newValue: string | null;
}
export interface AuditVerification { valid: boolean; checked: number; firstBrokenId: number | null }
export interface AuditFilter { from?: string; to?: string; action?: string; keyword?: string }

const query = (f: AuditFilter, extra: Record<string, string> = {}) => new URLSearchParams(Object.entries({ ...f, ...extra })
  .filter(([, v]) => v !== undefined && v !== "") as [string, string][]).toString();

export const auditApi = {
  list: (f: AuditFilter, before?: number) => request<AuditRow[]>("GET", `/api/v1/admin/audit?${query(f, before ? { before: String(before) } : {})}`),
  exportUrl: (f: AuditFilter) => `${config().apiUrl}/api/v1/admin/audit/export?${query(f)}`,
  verify: () => request<AuditVerification>("GET", "/api/v1/admin/audit/verify"),
};
