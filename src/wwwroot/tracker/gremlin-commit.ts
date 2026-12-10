const gremlinCommitBase =
	"https://github.com/Lulalaby/discord-api-docs/commit/";
const commitSha = /^[a-f0-9]{7,40}$/i;

export function gremlinCommitSha(url?: string) {
	return url?.match(/\/commit\/([0-9a-f]{7,40})(?:[/?#]|$)/i)?.[1] ?? null;
}

export function gremlinCommitInput(url?: string) {
	const value = url ?? "";
	const sha = value.slice(gremlinCommitBase.length);
	return value.toLowerCase().startsWith(gremlinCommitBase.toLowerCase()) &&
		commitSha.test(sha)
		? sha
		: value;
}

export function gremlinCommitUrl(input: string) {
	const value = input.trim();
	return commitSha.test(value)
		? gremlinCommitBase + value.toLowerCase()
		: value;
}
