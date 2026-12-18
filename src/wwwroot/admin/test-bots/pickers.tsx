import { useState, useId, useRef, useEffect } from "react";
import { TextInput, Text } from "@discord/mana";
import {
	emptyIds,
	type RegistryMember,
	memberName,
	type RegistryOption,
} from "./model";

type PickerOption = { value: string; label: string };

function RegistrySearchPicker({
	label,
	selected,
	selectedLabel,
	placeholder,
	disabled = false,
	findOptions,
	onChange,
	onSearch,
}: {
	label: string;
	selected: string;
	selectedLabel: string;
	placeholder: string;
	disabled?: boolean;
	findOptions: (term: string) => PickerOption[];
	onChange: (id: string) => void;
	onSearch?: (term: string) => void;
}) {
	// Keep the input and filtering on the same query so async options never write to the field.
	const [query, setQuery] = useState<string | null>(null);
	const [highlightedId, setHighlightedId] = useState<string | null>(null);
	const listboxId = useId();
	const listRef = useRef<HTMLUListElement>(null);
	const open = query !== null && !disabled;
	const options = open ? findOptions(query.trim().toLowerCase()) : [];
	const activeOption =
		options.find((option) => option.value === highlightedId) ?? options[0];
	const getOptionId = (id: string) => listboxId + "-" + id;

	useEffect(() => {
		const list = listRef.current;
		if (!list || !highlightedId || activeOption?.value !== highlightedId)
			return;
		const option = document.getElementById(listboxId + "-" + highlightedId);
		if (!option) return;
		const bounds = option.getBoundingClientRect();
		const viewport = list.getBoundingClientRect();
		if (bounds.top < viewport.top)
			list.scrollTop += bounds.top - viewport.top;
		else if (bounds.bottom > viewport.bottom)
			list.scrollTop += bounds.bottom - viewport.bottom;
	}, [activeOption?.value, highlightedId, listboxId]);

	function startSearch() {
		setQuery((current) => current ?? "");
	}

	function closeSearch() {
		setQuery(null);
		onSearch?.("");
		setHighlightedId(null);
	}

	function select(id: string) {
		closeSearch();
		onChange(id);
	}

	return (
		<div className="test-bot-picker">
			<TextInput
				aria-label={label}
				role="combobox"
				aria-autocomplete="list"
				aria-expanded={open}
				aria-controls={open ? listboxId : undefined}
				aria-activedescendant={
					open && activeOption
						? getOptionId(activeOption.value)
						: undefined
				}
				autoComplete="off"
				disabled={disabled}
				fullWidth
				value={query ?? selectedLabel}
				placeholder={placeholder}
				onFocus={startSearch}
				onClick={startSearch}
				onBlur={closeSearch}
				onChange={(value) => {
					if (listRef.current) listRef.current.scrollTop = 0;
					setQuery(value);
					onSearch?.(value);
					setHighlightedId(null);
				}}
				onKeyDown={(event) => {
					if (
						event.nativeEvent.isComposing ||
						event.nativeEvent.keyCode === 229
					)
						return;
					if (event.key === "Escape" && open) {
						event.preventDefault();
						event.stopPropagation();
						closeSearch();
					} else if (
						event.key === "ArrowDown" ||
						event.key === "ArrowUp"
					) {
						event.preventDefault();
						if (!open) startSearch();
						else if (options.length) {
							const index = options.findIndex(
								(option) =>
									option.value === activeOption?.value,
							);
							const next =
								(index +
									(event.key === "ArrowDown" ? 1 : -1) +
									options.length) %
								options.length;
							setHighlightedId(options[next].value);
						}
					} else if (event.key === "Enter" && open && activeOption) {
						event.preventDefault();
						select(activeOption.value);
					}
				}}
			/>
			{open && (
				<ul
					id={listboxId}
					ref={listRef}
					role="listbox"
					aria-label={label}
					className="mana-combobox-popout test-bot-picker-options"
					onMouseDown={(event) => {
						if (
							(event.target as Element).closest('[role="option"]')
						)
							event.preventDefault();
					}}
				>
					{options.length ? (
						options.map((option) => (
							<li
								key={option.value}
								id={getOptionId(option.value)}
								role="option"
								aria-selected={option.value === selected}
								className="mana-combobox-option"
								data-active={
									option.value === activeOption?.value
										? ""
										: undefined
								}
								onClick={() => select(option.value)}
							>
								<span className="test-bot-option-label">
									{option.label}
								</span>
							</li>
						))
					) : (
						<li role="presentation" className="mana-combobox-empty">
							No matches
						</li>
					)}
				</ul>
			)}
		</div>
	);
}

export function MemberPicker({
	label,
	members,
	selected = "",
	excluded = emptyIds,
	disabled = false,
	onChange,
	onSearch,
	disabledPlaceholder = "10 maintainers selected",
	hideIds = false,
}: {
	label: string;
	members: RegistryMember[];
	selected?: string;
	excluded?: string[];
	disabledPlaceholder?: string;
	hideIds?: boolean;
	disabled?: boolean;
	onChange: (id: string) => void;
	onSearch?: (term: string) => void;
}) {
	const selectedPerson = selected
		? members.find((person) => person.id === selected)
		: undefined;
	const selectedLabel = selectedPerson
		? memberName(selectedPerson)
		: selected && hideIds ? "Bot ID hidden" : selected;
	function findMembers(term: string) {
		const excludedIds = new Set(excluded);
		const results: PickerOption[] = [];
		for (const person of members) {
			if (excludedIds.has(person.id)) continue;
			const name = memberName(person);
			const username =
				person.username && name !== person.username
					? " (@" + person.username + ")"
					: "";
			const named = name + username;
			const matchesName = named.toLowerCase().includes(term);
			const matchesId = !!term && person.id.includes(term);
			if (matchesName || matchesId)
				results.push({
					value: person.id,
					label:
						matchesId && !matchesName && !hideIds
							? named + " · " + person.id
							: named,
				});
			if (results.length >= 30) break;
		}
		return results;
	}

	return (
		<RegistrySearchPicker
			label={label}
			selected={selected}
			selectedLabel={selectedLabel}
			disabled={disabled}
			placeholder={
				disabled
					? disabledPlaceholder
					: hideIds ? "Search by name or username" : "Search by name, username or ID"
			}
			findOptions={findMembers}
			onChange={onChange}
			onSearch={onSearch}
		/>
	);
}

export function LibraryPicker({
	libraries,
	selected,
	onChange,
}: {
	libraries: RegistryOption[];
	selected: string;
	onChange: (id: string) => void;
	onSearch?: (term: string) => void;
}) {
	const selectedLibrary = libraries.find(
		(library) => library.id === selected,
	);
	const unavailableLabel = "Unavailable library (keep link)";
	const emptyOption = { value: "", label: "No library" };
	const options = [
		emptyOption,
		...libraries.map(({ id, name }) => ({ value: id, label: name })),
	];
	if (selected && !selectedLibrary)
		options.push({ value: selected, label: unavailableLabel });

	return (
		<div className="test-bot-picker">
			<Text variant="text-sm/medium" tag="span">
				Library (optional)
			</Text>
			<RegistrySearchPicker
				label="Library (optional)"
				selected={selected}
				selectedLabel={
					selectedLibrary?.name ?? (selected ? unavailableLabel : "")
				}
				placeholder="Search libraries"
				onChange={onChange}
				findOptions={(term) =>
					options.filter((option) =>
						option.label.toLowerCase().includes(term),
					)
				}
			/>
		</div>
	);
}
