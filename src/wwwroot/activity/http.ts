export function describeActivityError(
	cause: unknown,
	fallback = "The Activity did not provide an error message.",
): string {
	if (typeof cause === "string")
		return cause.trim() === "[object Object]"
			? fallback
			: cause.trim().slice(0, 400) || fallback;

	if (typeof cause === "object" && cause !== null) {
		const value = cause as {
			message?: unknown;
			code?: unknown;
			data?: unknown;
		};
		const nested =
			typeof value.data === "object" && value.data !== null
				? (value.data as { message?: unknown; code?: unknown })
				: null;
		const message = [value.message, nested?.message].find(
			(item): item is string =>
				typeof item === "string" &&
				item.trim() !== "" &&
				item.trim() !== "[object Object]",
		);
		const code = [value.code, nested?.code].find(
			(item) =>
				(typeof item === "number" && Number.isFinite(item)) ||
				(typeof item === "string" && /^[A-Z0-9_-]{1,32}$/i.test(item)),
		);
		if (message) return message.trim().slice(0, 400);
		if (code !== undefined) return `${fallback} (Code ${code}.)`;
	}

	return fallback;
}

/**
 * Small HTTP error wrapper used so callers can branch on status codes cleanly.
 */
export class HttpError extends Error {
	public readonly status: number;

	public constructor(status: number, message: string) {
		super(message);
		this.name = "HttpError";
		this.status = status;
	}
}

/**
 * Fetches JSON with session cookies and normalized error messages.
 */
export async function fetchJson<T>(
	input: RequestInfo | URL,
	init?: RequestInit,
) {
	const response = await fetch(input, {
		credentials: "include",
		...init,
	});
	if (!response.ok) {
		let message = `${response.status} ${response.statusText}`;

		try {
			const payload = (await response.json()) as {
				message?: string;
				title?: string;
				detail?: string;
				errors?: Record<string, string[]>;
			};
			if (payload?.message) {
				message = payload.message;
			} else if (payload?.detail) {
				message = payload.detail;
			} else if (payload?.title) {
				message = payload.title;
			} else if (payload?.errors) {
				const validationMessage = Object.entries(payload.errors)
					.flatMap(([key, values]) =>
						values.map((value) => `${key}: ${value}`),
					)
					.join(" | ");
				if (validationMessage) {
					message = validationMessage;
				}
			}
		} catch {
			// The response did not contain a JSON problem payload.
		}

		throw new HttpError(response.status, message);
	}

	if (response.status === 204) {
		return undefined as T;
	}

	return response.json() as Promise<T>;
}
