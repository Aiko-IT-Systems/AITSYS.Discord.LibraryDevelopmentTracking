import { useSyncExternalStore, type ReactNode } from "react";

const stackedLibraryRowsQuery = "(max-width: 700px)";

function subscribeToStackedRows(onChange: () => void) {
	const media = window.matchMedia(stackedLibraryRowsQuery);
	media.addEventListener("change", onChange);
	return () => media.removeEventListener("change", onChange);
}

function showStackedRows() {
	return window.matchMedia(stackedLibraryRowsQuery).matches;
}

export function useStackedLibraryRows() {
	return useSyncExternalStore(subscribeToStackedRows, showStackedRows);
}

export function StackedLibraryRow({ title, status, version, implementation, actions }: {
	title: ReactNode;
	status: ReactNode;
	version?: string;
	implementation: ReactNode;
	actions: ReactNode;
}) {
	return (
		<li className="library-listing-entry">
			<h3>{title}</h3>
			<dl>
				<div><dt>Status</dt><dd>{status}</dd></div>
				{version !== undefined && <div><dt>Version</dt><dd>{version}</dd></div>}
				<div><dt>Implementation</dt><dd>{implementation}</dd></div>
			</dl>
			{actions}
		</li>
	);
}
