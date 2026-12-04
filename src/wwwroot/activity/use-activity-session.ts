import { useRef, useState } from "react";
import { fetchJson, HttpError } from "./http";
import { ActivityReloadRequiredError, ensureActivitySession, type SessionResponse } from "./session";

export function useActivitySession() {
	const [authMessage, setAuthMessage] = useState("Connecting to Discord…");
	const [authProgress, setAuthProgress] = useState(8);
	const [authDetail, setAuthDetail] = useState("");
	const [authFailed, setAuthFailed] = useState(false);
	const [session, setSession] = useState<SessionResponse | null>(null);
	const sessionRecovery = useRef<Promise<SessionResponse> | null>(null);
	const [recoveryError, setRecoveryError] = useState<ActivityReloadRequiredError | null>(null);

	const setAuth = (
		message: string,
		progress: number,
		detail?: string,
		failed = false,
	) => {
		setAuthMessage(message);
		setAuthProgress(Math.max(0, Math.min(progress, 100)));
		setAuthDetail(detail ?? "");
		setAuthFailed(failed);
	};

	async function fetchActivityJson<T>(
		input: RequestInfo | URL,
		init?: RequestInit,
	) {
		try {
			return await fetchJson<T>(input, init);
		} catch (error) {
			if (!(error instanceof HttpError) || error.status !== 401)
				throw error;

			if (!sessionRecovery.current) {
				const recovery = ensureActivitySession(() => {}).then(
					({ session: refreshedSession }) => {
						setSession(refreshedSession);
						setRecoveryError(null);
						return refreshedSession;
					},
					(cause) => {
						if (cause instanceof ActivityReloadRequiredError)
							setRecoveryError(cause);
						throw cause;
					},
				);
				sessionRecovery.current = recovery;
			}

			const recovery = sessionRecovery.current;
			try {
				await recovery;
			} finally {
				if (sessionRecovery.current === recovery)
					sessionRecovery.current = null;
			}

			return fetchJson<T>(input, init);
		}
	}

	return { session, setSession, authMessage, authProgress, authDetail, authFailed, setAuth, fetchActivityJson,
		recoveryError, dismissRecoveryError: () => setRecoveryError(null) };
}
