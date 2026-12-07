import { request } from "./client";

/** Policy types as the server numbers them; only these have settings in BlueChat (docs/00 D51). */
export const PolicyType = { Messaging: 0, Meeting: 1, Calling: 2, Events: 3, AppPermission: 4, AppSetup: 5, Guest: 6, Teams: 8 } as const;

export interface Policy { id: string; type: number; name: string; isDefault: boolean; settings: Record<string, unknown>; assigned: number }
export interface EffectivePolicy { type: number; policyId: string | null; policyName: string | null; assigned: boolean; settings: Record<string, unknown> }

export const policiesApi = {
  list: (type: number) => request<Policy[]>("GET", `/api/v1/admin/policies?type=${type}`),
  create: (type: number, name: string, settings: Record<string, unknown>) => request<Policy>("POST", "/api/v1/admin/policies", { type, name, settings }),
  update: (id: string, type: number, name: string, settings: Record<string, unknown>) =>
    request<Policy>("PUT", `/api/v1/admin/policies/${id}`, { type, name, settings }),
  makeDefault: (id: string) => request<Policy>("PUT", `/api/v1/admin/policies/${id}/default`),
  remove: (id: string) => request<boolean>("DELETE", `/api/v1/admin/policies/${id}`),
  assign: (id: string, userIds: string[]) => request<Policy>("POST", `/api/v1/admin/policies/${id}/assignments`, { userIds }),
  unassign: (type: number, userId: string) => request<boolean>("DELETE", `/api/v1/admin/policies/assignments/${type}/${userId}`),
  effective: (userId: string) => request<EffectivePolicy[]>("GET", `/api/v1/admin/policies/users/${userId}`),
};
