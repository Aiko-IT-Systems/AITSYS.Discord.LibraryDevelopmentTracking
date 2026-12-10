import { useEffect, useRef, useState } from "react";
import type { PresenceEditor } from "./edit-presence";

type BusyEditors = Record<string, PresenceEditor>;
type Preview = { featureId: string; implementationId: string };

function randomDelay(minimum: number, maximum: number) {
	return minimum + Math.floor(Math.random() * (maximum - minimum + 1));
}

// Design mode exercises the live UI without claiming leases or sending fake writes.
export function useEditPresenceDemo(
	enabled: boolean,
	featureId: string | null,
	candidateIds: string[],
	viewer: PresenceEditor | null,
	excludedId: string | null,
	realEditors: BusyEditors,
): BusyEditors {
	const [preview, setPreview] = useState<Preview | null>(null);
	const current = useRef({ candidateIds, excludedId, realEditors });
	current.current = { candidateIds, excludedId, realEditors };
	const activeFeature =
		enabled && viewer && candidateIds.length > 0 ? featureId : null;

	useEffect(() => {
		setPreview(null);
		if (!activeFeature) return;

		let timer: number | undefined;
		const rotate = () => {
			const { candidateIds, excludedId, realEditors } = current.current;
			const available = candidateIds.filter(
				(id) => id !== excludedId && !Object.hasOwn(realEditors, id),
			);
			if (document.hidden || available.length === 0) {
				timer = window.setTimeout(rotate, randomDelay(4_000, 9_000));
				return;
			}

			const implementationId =
				available[Math.floor(Math.random() * available.length)];
			setPreview({ featureId: activeFeature, implementationId });
			timer = window.setTimeout(
				() => {
					setPreview(null);
					timer = window.setTimeout(
						rotate,
						randomDelay(4_000, 9_000),
					);
				},
				randomDelay(4_000, 8_000),
			);
		};
		timer = window.setTimeout(rotate, randomDelay(2_000, 5_000));
		return () => window.clearTimeout(timer);
	}, [activeFeature]);

	if (!viewer || !activeFeature || preview?.featureId !== activeFeature)
		return realEditors;

	const { implementationId } = preview;
	if (
		!candidateIds.includes(implementationId) ||
		implementationId === excludedId ||
		Object.hasOwn(realEditors, implementationId)
	)
		return realEditors;

	return {
		...realEditors,
		[implementationId]: {
			...viewer,
			displayName: "Preview editor (simulated)",
		},
	};
}
