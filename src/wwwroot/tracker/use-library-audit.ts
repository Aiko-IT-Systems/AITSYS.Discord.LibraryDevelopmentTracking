import { useState } from "react";
import type { ActivityJsonFetcher } from "../activity/request-types";
import type { ImplementationAudit, Library } from "./model";

export function useLibraryAudit({
	fetchActivityJson,
	showError,
}: {
	fetchActivityJson: ActivityJsonFetcher;
	showError: (cause: unknown, title?: string) => void;
}) {
	const [auditLibrary, setAuditLibrary] = useState<Library | null>(null);
	const [auditEntries, setAuditEntries] = useState<ImplementationAudit[]>([]);
	const [auditLoading, setAuditLoading] = useState(false);

	async function openLibraryAudit(library: Library) {
		setAuditLibrary(library);
		setAuditEntries([]);
		setAuditLoading(true);
		try {
			const entries = await fetchActivityJson<ImplementationAudit[]>(
				`/api/v1/activity/implementations/${encodeURIComponent(library.id)}/audit`,
			);
			setAuditEntries(entries);
		} catch (cause) {
			showError(cause, "Couldn't load the implementation history");
			setAuditLibrary(null);
		} finally {
			setAuditLoading(false);
		}
	}

	return {
		auditLibrary,
		auditEntries,
		auditLoading,
		openLibraryAudit,
		closeLibraryAudit: () => setAuditLibrary(null),
	};
}
