import { createRoot } from "react-dom/client";
import { TrackerMarkdown } from "../tracker/tracker-markdown";

export function mountFeatureDescription(element: HTMLElement, value: string) {
	const root = createRoot(element);
	root.render(<TrackerMarkdown value={value} />);
	return () => root.unmount();
}
