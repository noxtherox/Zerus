/**
 * Vault-wide default folder ("type") for new notes created outside a type.
 *
 * Stored in `.zerus/note-defaults.json` so every device opening the vault
 * shares it. The file format is shared with the native Apple apps:
 * `{"version": 1, "defaultFolder": "Notes"}`.
 */

export const NOTE_DEFAULTS_PATH = ".zerus/note-defaults.json";
export const NOTE_DEFAULTS_VERSION = 1;
/** Used when neither the vault, this device nor an existing Inbox folder decides. */
export const FALLBACK_DEFAULT_FOLDER = "Notes";
/** Folder name older Zerus versions created notes in; kept so those vaults don't change. */
export const LEGACY_DEFAULT_FOLDER = "inbox";

const MAX_SEGMENTS = 8;
const MAX_SEGMENT_BYTES = 100;
const ASSETS_DIR = "assets";
// eslint-disable-next-line no-control-regex
const FORBIDDEN_SEGMENT_CHARS = /[\\:\u0000-\u001f\u007f]/;

export type NoteDefaultsData = Record<string, unknown>;

/** Whether `value` is a valid vault-relative `defaultFolder` path. */
export function isValidDefaultFolder(value: unknown): value is string {
  if (typeof value !== "string") return false;
  const segments = value.split("/");
  if (segments.length < 1 || segments.length > MAX_SEGMENTS) return false;
  if (segments[0] === ASSETS_DIR) return false;
  const encoder = new TextEncoder();
  return segments.every(
    (segment) =>
      segment.length > 0 &&
      !segment.startsWith(".") &&
      !FORBIDDEN_SEGMENT_CHARS.test(segment) &&
      encoder.encode(segment).length <= MAX_SEGMENT_BYTES,
  );
}

/** Valid folder path as type segments, or null. */
export function defaultFolderPath(value: unknown): string[] | null {
  return isValidDefaultFolder(value) ? value.split("/") : null;
}

/** Parses the file's JSON object; anything else reads as an empty object. */
export function parseNoteDefaultsData(raw: string | null | undefined): NoteDefaultsData {
  if (!raw) return {};
  try {
    const parsed = JSON.parse(raw) as unknown;
    return parsed && typeof parsed === "object" && !Array.isArray(parsed)
      ? (parsed as NoteDefaultsData)
      : {};
  } catch {
    return {};
  }
}

/** Reads the valid `defaultFolder` from raw file text; missing or invalid reads as null. */
export function parseDefaultFolder(raw: string | null | undefined): string[] | null {
  return defaultFolderPath(parseNoteDefaultsData(raw).defaultFolder);
}

function sortKeys(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(sortKeys);
  if (value && typeof value === "object") {
    return Object.fromEntries(
      Object.keys(value as Record<string, unknown>)
        .sort()
        .map((key) => [key, sortKeys((value as Record<string, unknown>)[key])]),
    );
  }
  return value;
}

/**
 * Applies a new `defaultFolder` (or removes it with `null`) to the existing
 * file text, preserving unknown keys. Returns the text to write, or null when
 * nothing would change.
 */
export function updateNoteDefaultsText(
  raw: string | null | undefined,
  defaultFolder: string[] | null,
): string | null {
  const data = { ...parseNoteDefaultsData(raw) };
  const current = defaultFolderPath(data.defaultFolder);
  if (defaultFolder) {
    const next = defaultFolder.join("/");
    if (!isValidDefaultFolder(next)) {
      throw new Error(`“${next}” cannot be used as the default folder.`);
    }
    if (current?.join("/") === next && data.version === NOTE_DEFAULTS_VERSION) return null;
    data.defaultFolder = next;
  } else {
    if (!("defaultFolder" in data)) return null;
    delete data.defaultFolder;
  }
  data.version = NOTE_DEFAULTS_VERSION;
  return `${JSON.stringify(sortKeys(data), null, 2)}\n`;
}

export interface DefaultNoteTypeSources {
  /** Valid value from `.zerus/note-defaults.json`. */
  vaultFolder: string[] | null;
  /** This device's legacy per-vault localStorage preference. */
  legacyFolder: string[] | null;
  /** Names of existing top-level folders (types) in the vault. */
  topLevelTypes: Iterable<string>;
}

/**
 * Resolves the effective default type: the vault setting, then this device's
 * legacy preference, then an existing top-level Inbox folder (any case, real
 * spelling), then "Notes".
 */
export function resolveDefaultNoteType({
  vaultFolder,
  legacyFolder,
  topLevelTypes,
}: DefaultNoteTypeSources): string[] {
  if (vaultFolder?.length && isValidDefaultFolder(vaultFolder.join("/"))) {
    return [...vaultFolder];
  }
  if (legacyFolder?.length && isValidDefaultFolder(legacyFolder.join("/"))) {
    return [...legacyFolder];
  }
  for (const name of topLevelTypes) {
    if (name.toLowerCase() === LEGACY_DEFAULT_FOLDER) return [name];
  }
  return [FALLBACK_DEFAULT_FOLDER];
}

/**
 * Choices for the "Default type" setting: the current effective default
 * first, then every existing type that is a valid default folder.
 */
export function defaultNoteTypeOptions(
  defaultNoteType: string[],
  existingTypePaths: Iterable<string[]>,
): string[][] {
  const seen = new Set<string>();
  const options: string[][] = [];
  for (const path of [defaultNoteType, ...existingTypePaths]) {
    const key = path.join("/");
    if (!path.length || seen.has(key) || !isValidDefaultFolder(key)) continue;
    seen.add(key);
    options.push(path);
  }
  return options;
}

function isWithinType(path: string[], typePath: string[]): boolean {
  return (
    typePath.length > 0 &&
    path.length >= typePath.length &&
    typePath.every((segment, index) => path[index] === segment)
  );
}

/** The default type after renaming `oldPath`, or null when the rename doesn't affect it. */
export function defaultNoteTypeAfterRename(
  defaultNoteType: string[],
  oldPath: string[],
  newPath: string[],
): string[] | null {
  if (!isWithinType(defaultNoteType, oldPath)) return null;
  return [...newPath, ...defaultNoteType.slice(oldPath.length)];
}

/** Whether deleting `deletedPath` removes the default type (so it must fall back). */
export function deletingTypeRemovesDefault(
  defaultNoteType: string[],
  deletedPath: string[],
): boolean {
  return isWithinType(defaultNoteType, deletedPath);
}

/** Whether the legacy device value should be copied into the vault file. */
export function shouldMigrateLegacyDefault(
  vaultFolder: string[] | null,
  legacyFolder: string[] | null,
): legacyFolder is string[] {
  return (
    !vaultFolder &&
    !!legacyFolder?.length &&
    isValidDefaultFolder(legacyFolder.join("/"))
  );
}
