import { request } from "./client";

export interface CustomRole {
  id: string; name: string; description: string | null; permissions: string[];
  members: { userId: string; displayName: string; email: string | null }[];
}

export interface CustomRoles { roles: CustomRole[]; grantable: string[] }

/** Custom admin roles (T-527). */
export const customRolesApi = {
  list: () => request<CustomRoles>("GET", "/api/v1/admin/custom-roles"),
  create: (name: string, description: string, permissions: string[]) =>
    request<CustomRole>("POST", "/api/v1/admin/custom-roles", { name, description: description.trim() || null, permissions }),
  update: (id: string, name: string, description: string, permissions: string[]) =>
    request<CustomRole>("PUT", `/api/v1/admin/custom-roles/${id}`, { name, description: description.trim() || null, permissions }),
  remove: (id: string) => request<boolean>("DELETE", `/api/v1/admin/custom-roles/${id}`),
  assign: (id: string, userIds: string[]) => request<CustomRole>("POST", `/api/v1/admin/custom-roles/${id}/members`, { userIds }),
  unassign: (id: string, userId: string) => request<CustomRole>("DELETE", `/api/v1/admin/custom-roles/${id}/members/${userId}`),
};
