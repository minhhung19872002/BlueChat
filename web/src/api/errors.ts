// The error every API call throws; kept apart from client.ts so modules that only need it (and their tests) do not load
// the client, its i18n and its auth.

export interface ApiFieldError {
  field: string;
  code: string;
  message: string;
}

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly code: string,
    public readonly title: string,
    public readonly fieldErrors: ApiFieldError[] = [],
  ) {
    super(title);
  }
}
