import type { Chart } from "chart.js";
import { useRef, useState } from "react";
import {
	openActivityShareContent,
	openActivityShareMoment,
	shareActivityLink,
} from "../activity/discord-actions";
import type { ActivityJsonFetcher } from "../activity/request-types";
import {
	createChartShareImage,
	fileToDataUrl,
	type ShareImageResponse,
} from "./chart-share-image";
import type { TrackerDetails } from "./model";

export function useTrackerSharing({
	currentTracker,
	fetchActivityJson,
	showError,
}: {
	currentTracker: TrackerDetails | null;
	fetchActivityJson: ActivityJsonFetcher;
	showError: (cause: unknown, title?: string) => void;
}) {
	const [shareBusy, setShareBusy] = useState(false);
	const [shareChartBusy, setShareChartBusy] = useState<string | null>(null);
	const [shareChartDialogKind, setShareChartDialogKind] = useState<
		"status" | "language" | null
	>(null);
	const [shareChartContent, setShareChartContent] = useState("");
	const statusChart = useRef<Chart | null>(null);
	const languageChart = useRef<Chart | null>(null);

	async function shareCurrentActivity() {
		if (!currentTracker) return;
		setShareBusy(true);
		try {
			await shareActivityLink(
				currentTracker.customId,
				`Open ${currentTracker.title} in Library Tracking.`,
			);
		} catch (cause) {
			showError(cause, "Couldn't share this Activity link");
		} finally {
			setShareBusy(false);
		}
	}

	function openShareChartDialog(kind: "status" | "language") {
		setShareChartContent("");
		setShareChartDialogKind(kind);
	}

	async function shareChart() {
		const kind = shareChartDialogKind;
		if (!currentTracker || !kind) return;
		const content = shareChartContent.trim();
		const chart =
			kind === "status" ? statusChart.current : languageChart.current;
		const chartTitle =
			kind === "status" ? "Implementation status" : "Language support";
		setShareChartBusy(kind);
		try {
			const image = await createChartShareImage(
				currentTracker,
				chart,
				chartTitle,
			);
			setShareChartDialogKind(null);
			if (content) {
				await openActivityShareContent(
					await fileToDataUrl(image),
					image.name,
					content,
				);
			} else {
				const form = new FormData();
				form.append("image", image);
				const response = await fetchActivityJson<ShareImageResponse>(
					`/api/v1/activity/trackers/${encodeURIComponent(currentTracker.id)}/share-image`,
					{ method: "POST", body: form },
				);
				await openActivityShareMoment(response.mediaUrl);
			}
		} catch (cause) {
			showError(cause, "Couldn't share this chart image");
		} finally {
			setShareChartBusy(null);
		}
	}

	return {
		shareBusy,
		shareChartBusy,
		shareChartDialogKind,
		setShareChartDialogKind,
		shareChartContent,
		setShareChartContent,
		languageChart,
		openShareChartDialog,
		shareCurrentActivity,
		shareChart,
	};
}
