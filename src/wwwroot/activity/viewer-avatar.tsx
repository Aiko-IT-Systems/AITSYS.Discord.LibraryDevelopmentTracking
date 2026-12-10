import type { ViewerIdentity } from "./session";
import { useState } from "react";
import { openActivityUserPopout } from "./discord-actions";

export function ViewerAvatar({
	viewer,
	onError,
	className = "self-actor",
	editing = false,
}: {
	viewer: Pick<
		ViewerIdentity,
		"id" | "username" | "displayName" | "avatarHash"
	>;
	onError: (cause: unknown, title: string) => void;
	className?: string;
	editing?: boolean;
}) {
	const [failed, setFailed] = useState(false);
	const name = viewer.displayName?.trim() || viewer.username;
	const extension = viewer.avatarHash?.startsWith("a_") ? "gif" : "webp";
	return (
		<button
			className={className}
			type="button"
			aria-label={`Open ${name || `Discord user ${viewer.id}`} profile`}
			title={
				editing
					? `${name} is editing. Open Discord profile.`
					: `Open ${name}'s Discord profile`
			}
			onClick={(event) => {
				const bounds = event.currentTarget.getBoundingClientRect();
				void openActivityUserPopout(
					viewer.id,
					Math.round(bounds.left + bounds.width / 2),
					Math.round(bounds.bottom),
				).catch((cause) =>
					onError(cause, "Couldn't open this Discord profile"),
				);
			}}
		>
			{!viewer.avatarHash || failed ? (
				<span className="avatar avatar-fallback" aria-hidden="true">
					{Array.from(name)[0]?.toUpperCase() || "?"}
				</span>
			) : (
				<img
					className="avatar"
					src={`https://cdn.discordapp.com/avatars/${encodeURIComponent(viewer.id)}/${viewer.avatarHash}.${extension}?size=128`}
					alt=""
					onError={() => setFailed(true)}
				/>
			)}
		</button>
	);
}
