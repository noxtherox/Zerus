import { DEFAULT_PROPERTIES_PANE_LAYOUT, PROPERTIES_PANE_PATH, loadPropertiesPaneLayout, normalizePropertiesPaneLayout, type PropertiesPaneLayout } from "@/lib/properties-pane";
import { withTimeout } from "@/lib/async-timeout";
import { loadClipboardImage, writeImageClipboard } from "@/lib/image-clipboard";
import { reciprocalRelation } from "@/lib/reciprocal-relations";
import { stabilizeNoteLinks } from "@/lib/stable-note-links";
import { useMemo, useSyncExternalStore } from "react";
import { createEditNotifications } from "@/lib/edit-notifications";
import { invoke, isTauri } from "@tauri-apps/api/core";
import { listen } from "@tauri-apps/api/event";
import { getCurrentWindow } from "@tauri-apps/api/window";
import { open as openDialog } from "@tauri-apps/plugin-dialog";
import { openPath } from "@tauri-apps/plugin-opener";
import {
  readFile,
  readTextFile,
  remove as removeFsFile,
  stat,
  watch,
  writeTextFile,
  type UnwatchFn,
  type WatchEvent,
} from "@tauri-apps/plugin-fs";
import {
  createNoteResolver,
  MAX_TYPE_DEPTH,
  TRASH_DIR,
  type Note,
  fileStem,
  getAllTypePaths,
  isExternalNote,
  isManagedSavedLinkNote,
  isRemoteUrl,
  isTrashed,
  logicalPath,
  normalizeFsPath,
  noteAbsolutePath,
  noteSnippet,
  noteReference,
  noteTitle,
  noteTypePath,
  notesOfTypeKey,
  sanitizeFileStem,
  typeKey,
} from "@/lib/note-utils";
import {
  type NoteAttachment,
  getNoteAttachments,
  formatAttachmentMarkdown,
  setNoteAttachments,
} from "@/lib/note-attachments";
import {
  type PropertyValue,
  getNoteProperties,
  noteBody,
  renameContentProperty,
  setContentProperty,
  withBody,
} from "@/lib/frontmatter";
import {
  isReservedZerusProperty,
  readZerusMetadata,
  setZerusState,
} from "@/lib/zerus-metadata";
import {
  type PropertyDef,
  type PropertySchemas,
  listPropertyValue,
  listSelections,
  effectivePropertyDefinitions,
  propertyDefinitionOwner,
} from "@/lib/properties";
import {
  preserveRelationsForTypeMove,
  recoverLegacyMovedRelations,
} from "@/lib/relation-schema-migrations";
import {
  type TypeIcons,
  isTypeIconValue,
  suggestIconForType,
} from "@/lib/type-icons";
import type { VaultBackend, VaultFile, VaultFileEntry } from "@/lib/vault/backend";
import { BrowserVault } from "@/lib/vault/browser";
import { DesktopVault } from "@/lib/vault/desktop";
import { GoogleDriveVault } from "@/lib/vault/google-drive";
import {
  decodeDriveBytes,
  driveFetch,
  driveTransport,
  findDriveFile,
  savedDriveVault,
  saveDriveVault,
  type DriveFile,
  type DriveVaultSelection,
} from "@/lib/google-drive";
import { compactStartupNotes, hasLargeStartupCache, readLargeStartupCache, writeLargeStartupCache } from "@/lib/startup-cache";
import { MobileFolderVault, MobileVault } from "@/lib/vault/mobile";
import {
  clearMobileVaultFolder,
  openMobileFile,
  openMobileFileData,
  pickMobileExternalNotes,
  pickMobileFiles,
  pickMobileFileLocationFolder,
  pickMobileVaultFolder,
  restoreMobileVaultFolder,
} from "@/lib/mobile-vault-picker";
import type { ChooseFileStorage, FileStorageMode } from "@/lib/file-storage";
import { showError } from "@/utils/toast";
import { mobileDiagnostic } from "@/lib/mobile-diagnostics";
import {
  clearLegacyDefaultNoteType,
  loadLegacyDefaultNoteType,
} from "@/lib/note-preferences";
import {
  NOTE_DEFAULTS_PATH,
  parseDefaultFolder,
  resolveDefaultNoteType,
  shouldMigrateLegacyDefault,
  updateNoteDefaultsText,
} from "@/lib/note-defaults";
import {
  fileNameFromPath,
  googleDriveLocationRoot,
  getFileHubReference,
  isMarkdownFilePath,
  mostSpecificLocation,
  parseFileLocations,
  pathInsideRoot,
  parseGoogleDriveLocation,
  removeFileHubReference,
  resolveFileHubReference,
  serializeFileLocations,
  setFileHubReference,
  type FileHubReference,
  type FileLocationDefinition,
  type ResolvedFileHub,
} from "@/lib/file-hubs";
import {
  getLinkHubReference,
  linkDisplayName,
  setLinkHubReference,
  withoutLinkMarkdown,
  withLinkMarkdown,
} from "@/lib/link-hubs";
import { normalizeExternalUrl, openExternalUrl } from "@/lib/external-links";
import {
  normalizeSavedTypeViews,
  normalizeTypeViewConfig,
  normalizeTypeViewConfigs,
  type SavedTypeView,
  type SavedTypeViews,
  type TypeViewConfig,
  type TypeViewConfigs,
} from "@/lib/note-views";
import {
  loadDesktopVaults,
  rememberDesktopVault,
  type DesktopVaultEntry,
} from "@/lib/vault-registry";
import {
  DEFAULT_HISTORY_SETTINGS,
  type HistorySettings,
  type HistorySource,
  type NoteHistoryVersion,
  clearAllHistory as clearAllStoredHistory,
  clearNoteHistory as clearStoredNoteHistory,
  listNoteHistory,
  loadHistorySettings,
  materializeHistoryImages,
  preserveCurrentZerusMetadata,
  recordNoteHistory,
  saveHistorySettings,
  updateHistoryVersion,
} from "@/lib/note-history";
import { ImageUrlCache } from "@/lib/image-url-cache";
import {
  changeNoteRevision, listTrashedRevisions, purgeRevisionTrash, readNoteRevisions, REVISION_TRANSACTION_KEY,
  type NoteRevisions, type RevisionAction, type TrashedNoteRevision,
} from "@/lib/note-revisions";
import {
  createImageMutationQueue,
  imageReferenceCount,
  loadedNotesShareImage,
  moveImageWithRollback,
  unloadedNotesReferenceImage,
} from "@/lib/image-lifecycle";
import {
  markdownImageReferences,
  replaceMarkdownImageReferences,
} from "@/lib/markdown-image-references";

const VAULT_PATH_KEY = "zerus.vaultPath";
const EXTERNAL_PATHS_KEY = "zerus.externalPaths";
const FILE_LOCATION_MAPPINGS_KEY = "zerus.fileLocationMappings.v1";
const FILE_HUB_MAPPINGS_KEY = "zerus.fileHubMappings.v1";
const STARTUP_CACHE_KEY_PREFIX = "zerus.startupCache.v1.";
const SAVED_LINKS_DIR = ".zerus/links";
const SAVED_LINKS_INDEX_PATH = ".zerus/links.json";
const TRASHED_IMAGES_INDEX_PATH = ".zerus/trashed-images.json";
const FLUSH_DELAY_MS = 5_000;
const MOBILE_NOTE_PAGE_SIZE = 30;
const MOBILE_SYNC_INTERVAL_MS = 60_000;

function isManagedSavedLink(note: Note): boolean {
  return isManagedSavedLinkNote(note);
}

export interface VaultState {
  status: "booting" | "pick-vault" | "loading" | "ready" | "error";
  /** Where notes are stored — absolute folder path on desktop. */
  location: string | null;
  isDesktop: boolean;
  notes: Note[];
  /** Recoverable image attachments currently held in Zerus Trash. */
  trashedImages: TrashedImage[];
  trashedRevisions: TrashedNoteRevision[];
  revisionVersion: number;
  /** Total non-trashed vault notes, including notes whose bodies are not loaded yet. */
  totalNoteCount: number;
  /** Direct note totals keyed by exact type path. */
  typeNoteCounts: Readonly<Record<string, number>>;
  isNotePaginationEnabled: boolean;
  hasMoreNotes: boolean;
  isLoadingMoreNotes: boolean;
  /** Types that exist as folders even without notes in them (empty types). */
  extraTypes: string[][];
  /** Property definitions, keyed by top-level type key ("work"). */
  schemas: PropertySchemas;
  /** Custom Tabler icon per type, keyed by full type key ("work/projects"). */
  typeIcons: TypeIcons;
  /** Valid `defaultFolder` from `.zerus/note-defaults.json`, shared by all devices. */
  noteDefaultFolder: string[] | null;
  /** Effective type for new notes created outside a type (see resolveDefaultNoteType). */
  defaultNoteType: string[];
  /** Portable view configuration per folder-backed note type. */
  typeViews: TypeViewConfigs;
  /** Named portable view presets per folder-backed note type. */
  savedTypeViews: SavedTypeViews;
  /** Synced names/IDs for portable base folders. Absolute roots stay local. */
  fileLocations: FileLocationDefinition[];
  /** Notes temporarily locked while a close or move operation commits. */
  busyNoteIds: ReadonlySet<string>;
  /** External note whose close was blocked by a failed save, awaiting a discard choice. */
  unsavedExternalCloseId: string | null;
  /** Notes whose real disk content has not arrived during startup refresh. */
  loadingNoteIds: ReadonlySet<string>;
  /** The cached note index is visible while the desktop vault refreshes. */
  isRefreshing: boolean;
  /** Simultaneous editor and disk edits awaiting an explicit user choice. */
  conflicts: Readonly<Record<string, NoteConflict>>;
  propertiesPaneLayout: PropertiesPaneLayout;
  propertiesPaneLayoutSaving: boolean;
  propertiesPaneLayoutError: string | null;
  historySettings: HistorySettings;
  historyError: string | null;
  error: string | null;
}

export interface TrashedImage {
  id: string;
  name: string;
  originalPath: string;
  trashPath: string;
  deletedAt: string;
  /** Note and source used to reattach the image when restored from Trash. */
  noteId?: string;
  markdown?: string;
}

export interface NoteConflict {
  noteId: string;
  currentContent: string;
  diskContent: string | null;
  diskPath: string;
  kind: "modified" | "deleted";
}

let state: VaultState = {
  status: "booting",
  location: null,
  isDesktop: false,
  notes: [],
  trashedImages: [],
  trashedRevisions: [],
  revisionVersion: 0,
  totalNoteCount: 0,
  typeNoteCounts: {},
  isNotePaginationEnabled: false,
  hasMoreNotes: false,
  isLoadingMoreNotes: false,
  extraTypes: [],
  schemas: {},
  typeIcons: {},
  noteDefaultFolder: null,
  defaultNoteType: resolveDefaultNoteType({
    vaultFolder: null,
    legacyFolder: null,
    topLevelTypes: [],
  }),
  typeViews: {},
  savedTypeViews: {},
  fileLocations: [],
  busyNoteIds: new Set(),
  unsavedExternalCloseId: null,
  loadingNoteIds: new Set(),
  isRefreshing: false,
  conflicts: {},
  propertiesPaneLayout: DEFAULT_PROPERTIES_PANE_LAYOUT,
  propertiesPaneLayoutSaving: false,
  propertiesPaneLayoutError: null,
  historySettings: DEFAULT_HISTORY_SETTINGS,
  historyError: null,
  error: null,
};

/** This device's legacy default for the open vault, kept only until migrated. */
let legacyDefaultNoteFolder: string[] | null = null;

let backend: VaultBackend | null = null;
let vaultLoadGeneration = 0;
let mobileNoteEntries: VaultFileEntry[] = [];
let mobileNoteLoad: Promise<void> | null = null;
let initialized = false;
const listeners = new Set<() => void>();
const pendingFlush = new Map<string, ReturnType<typeof setTimeout>>();
const inFlightFlush = new Map<string, Promise<boolean>>();
const pendingRevisionChanges = new Set<Promise<void>>();
const diskSnapshots = new Map<string, string>();
const externalPathRegistry = new Map<string, string>();
let desktopCloseHookInstalled = false;
let closingAfterFlush = false;
let desktopOpenHookInstalled = false;
let desktopOpenDrain: Promise<void> | null = null;
let desktopSyncTimer: ReturnType<typeof setInterval> | null = null;
let desktopSyncDebounceTimer: ReturnType<typeof setTimeout> | null = null;
let desktopSyncInFlight = false;
let desktopSyncRequested = false;
let mobileSyncTimer: ReturnType<typeof setInterval> | null = null;
let mobileSyncInFlight = false;
let desktopWatchGeneration = 0;
let stopDesktopWatch: UnwatchFn | null = null;
const desktopVaultChangeListeners = new Set<() => void>();
let typeViewsWriteInFlight: Promise<void> = Promise.resolve();
let savedTypeViewsWriteInFlight: Promise<void> = Promise.resolve();
const pendingDesktopOpenPaths: string[] = [];
const pendingStartupNoteLoads = new Map<string, Promise<void>>();
const startupEditedNoteIds = new Set<string>();
const pendingHistorySource = new Map<string, HistorySource>();
const historyWarnings = new Set<string>();
interface SuspendedVaultConflict {
  note: Note;
  conflict: NoteConflict;
}
const suspendedDesktopConflicts = new Map<string, SuspendedVaultConflict[]>();
const desktopOpenListeners = new Set<
  (
    ids: string[],
    firstNoteIsExternal: boolean,
    firstNoteIsFileHub: boolean,
  ) => void
>();

function conflictNoteKey(note: Note): string {
  return note.externalPath
    ? `external:${normalizeFsPath(note.externalPath)}`
    : `vault:${normalizeFsPath(note.path)}`;
}

/** Keeps unresolved edits alive while another desktop vault is open. */
function suspendCurrentDesktopConflicts(): void {
  if (backend?.kind !== "desktop" || !state.location) return;
  const suspended = Object.values(state.conflicts).flatMap((conflict) => {
    const note = state.notes.find((candidate) => candidate.id === conflict.noteId);
    return note ? [{ note: { ...note }, conflict: { ...conflict } }] : [];
  });
  if (suspended.length) suspendedDesktopConflicts.set(state.location, suspended);
  else suspendedDesktopConflicts.delete(state.location);
}

function restoreDesktopConflicts(
  location: string,
  notes: Note[],
): { notes: Note[]; conflicts: Record<string, NoteConflict> } {
  const suspended = suspendedDesktopConflicts.get(location);
  if (!suspended?.length) return { notes, conflicts: {} };

  suspendedDesktopConflicts.delete(location);
  const restoredNotes = [...notes];
  const conflicts: Record<string, NoteConflict> = {};
  for (const saved of suspended) {
    const key = conflictNoteKey(saved.note);
    const index = restoredNotes.findIndex((note) => conflictNoteKey(note) === key);
    const diskNote = index >= 0 ? restoredNotes[index] : saved.note;
    const note = {
      ...diskNote,
      content: saved.conflict.currentContent,
      updatedAt: saved.note.updatedAt,
    };
    if (index >= 0) restoredNotes[index] = note;
    else restoredNotes.push(note);
    conflicts[note.id] = {
      ...saved.conflict,
      noteId: note.id,
      diskPath: noteAbsolutePath(note, location) ?? saved.conflict.diskPath,
    };
  }
  return { notes: restoredNotes, conflicts };
}

function emit() {
  listeners.forEach((listener) => listener());
}

function historyOriginId(): string {
  const key = "zerus.historyOriginId.v1";
  try {
    const existing = localStorage.getItem(key);
    if (existing) return existing;
    const created = crypto.randomUUID();
    localStorage.setItem(key, created);
    return created;
  } catch {
    return "session";
  }
}

function localHistorySource(): HistorySource {
  if (backend?.kind === "mobile") return "mobile";
  if (backend?.kind === "browser") return "browser";
  return "desktop";
}

async function recordHistorySafely(
  noteId: string,
  before: string,
  after: string,
  source: HistorySource,
): Promise<void> {
  const targetBackend = backend;
  const note = state.notes.find((candidate) => candidate.id === noteId);
  if (!targetBackend || !note || isExternalNote(note)) return;
  try {
    await recordNoteHistory(targetBackend, {
      noteId,
      before,
      after,
      source,
      originId: historyOriginId(),
      settings: state.historySettings,
    });
    historyWarnings.delete(noteId);
    if (state.historyError) setState({ historyError: null });
  } catch (error) {
    const message = `Version history needs repair: ${String(error)}`;
    setState({ historyError: message });
    if (!historyWarnings.has(noteId)) {
      historyWarnings.add(noteId);
      showError(message);
    }
  }
}

const editNotifications = createEditNotifications(emit);

function* topLevelTypeNames(source: VaultState): Iterable<string> {
  for (const path of source.extraTypes) if (path[0]) yield path[0];
  for (const key of Object.keys(source.typeNoteCounts)) {
    const name = key.split("/")[0];
    if (name) yield name;
  }
  for (const note of source.notes) {
    if (isExternalNote(note) || isManagedSavedLinkNote(note) || isTrashed(note)) continue;
    const name = noteTypePath(note)[0];
    if (name) yield name;
  }
}

function effectiveDefaultNoteType(source: VaultState): string[] {
  const resolved = resolveDefaultNoteType({
    vaultFolder: source.noteDefaultFolder,
    legacyFolder: legacyDefaultNoteFolder,
    topLevelTypes: topLevelTypeNames(source),
  });
  // Keep the array identity stable so selectors don't rerender needlessly.
  return typeKey(resolved) === typeKey(source.defaultNoteType)
    ? source.defaultNoteType
    : resolved;
}

function setState(patch: Partial<VaultState>, editing = false) {
  state = { ...state, ...patch };
  if (
    !editing &&
    ("notes" in patch ||
      "extraTypes" in patch ||
      "typeNoteCounts" in patch ||
      "noteDefaultFolder" in patch)
  ) {
    const defaultNoteType = effectiveDefaultNoteType(state);
    if (defaultNoteType !== state.defaultNoteType) state = { ...state, defaultNoteType };
  }
  // The authoritative draft changes synchronously. Only React notifications
  // wait briefly so list filtering and other vault UI stay off the typing path.
  if (editing) editNotifications.schedule();
  else editNotifications.flush();
}

function subscribe(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export function useVault(): VaultState {
  return useSyncExternalStore(subscribe, () => state);
}

/** Subscribe to a stable field instead of rerendering on every vault change. */
export function useVaultSelector<T>(select: (vault: VaultState) => T): T {
  const getSnapshot = useMemo(() => () => select(state), [select]);
  return useSyncExternalStore(subscribe, getSnapshot);
}

export function getNotes(): Note[] {
  return state.notes;
}

export function getPropertySchemas(): PropertySchemas {
  return state.schemas;
}

export function prioritizeNoteLoad(id: string): Promise<void> {
  if (!state.loadingNoteIds.has(id) || !backend) {
    return Promise.resolve();
  }
  const existing = pendingStartupNoteLoads.get(id);
  if (existing) return existing;
  const activeBackend = backend;
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note) return Promise.resolve();
  const fileLoad = activeBackend instanceof DesktopVault
    ? activeBackend.loadFile(note.path)
    : activeBackend.loadFiles
      ? activeBackend.loadFiles([note.path]).then((files) => {
          const file = files.find((candidate) => candidate.path === note.path);
          if (!file) throw new Error(`Note could not be loaded: ${note.path}`);
          return file;
        })
      : activeBackend.readText(note.path).then((content) => ({ ...note, content }));
  const operation = withTimeout(fileLoad, 30_000,
    "The note is taking too long to load. Check your connection and retry.")
    .then((file) => {
      if (backend !== activeBackend) return;
      const current = state.notes.find((candidate) => candidate.id === id);
      if (!current || !state.loadingNoteIds.has(id)) return;
      const loaded = noteFromVaultFile(
        file,
        loadPinnedPaths(),
        loadArchivedPaths(),
        id,
      );
      diskSnapshots.set(id, file.content);
      const loadingNoteIds = new Set(state.loadingNoteIds);
      loadingNoteIds.delete(id);
      setState({
        notes: state.notes.map((candidate) =>
          candidate.id === id ? loaded : candidate,
        ),
        loadingNoteIds,
      });
      saveCurrentStartupCache(id);
    })
    .catch((error) => {
      console.error("Zerus: failed to prioritize startup note", error);
    })
    .finally(() => {
      pendingStartupNoteLoads.delete(id);
    });
  pendingStartupNoteLoads.set(id, operation);
  return operation;
}

/** Active vault access for vault-local feature metadata such as chat history. */
export function getVaultBackend(): VaultBackend | null {
  return backend;
}

function loadStringMap(key: string): Record<string, string> {
  try {
    const parsed = JSON.parse(localStorage.getItem(key) ?? "{}") as unknown;
    if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) return {};
    return Object.fromEntries(
      Object.entries(parsed).filter(
        (entry): entry is [string, string] => typeof entry[1] === "string",
      ),
    );
  } catch {
    return {};
  }
}

function saveStringMap(key: string, value: Record<string, string>) {
  try {
    localStorage.setItem(key, JSON.stringify(value));
  } catch {
    // Device-local mappings are best effort and can always be recreated.
  }
}

export function getFileLocationMappings(): Record<string, string> {
  return loadStringMap(FILE_LOCATION_MAPPINGS_KEY);
}

export function getFileHubMappings(): Record<string, string> {
  return loadStringMap(FILE_HUB_MAPPINGS_KEY);
}

function setFileLocationMapping(id: string, path: string | null) {
  const mappings = getFileLocationMappings();
  if (path) mappings[id] = path;
  else delete mappings[id];
  saveStringMap(FILE_LOCATION_MAPPINGS_KEY, mappings);
  setState({});
  promoteLocalFileHubs();
}

export function setFileHubMapping(id: string, path: string | null) {
  const mappings = getFileHubMappings();
  if (path) mappings[id] = path;
  else delete mappings[id];
  saveStringMap(FILE_HUB_MAPPINGS_KEY, mappings);
  setState({});
}

// ---- note display state, persisted per vault ------------------------------

function pinnedStorageKey(): string {
  return `zerus.pinned.${state.location ?? "browser"}`;
}

function loadPinnedPaths(): Set<string> {
  try {
    const raw = localStorage.getItem(pinnedStorageKey());
    if (raw) return new Set(JSON.parse(raw) as string[]);
  } catch {
    // ignore
  }
  return new Set();
}

function savePinnedPaths() {
  try {
    const paths = state.notes
      .filter((note) => note.pinned && !isExternalNote(note))
      .map((note) => logicalPath(note));
    localStorage.setItem(pinnedStorageKey(), JSON.stringify(paths));
  } catch {
    // ignore
  }
}

function archivedStorageKey(): string {
  return `zerus.archived.${state.location ?? "browser"}`;
}

function loadArchivedPaths(): Set<string> {
  try {
    const raw = localStorage.getItem(archivedStorageKey());
    if (raw) return new Set(JSON.parse(raw) as string[]);
  } catch {
    // ignore malformed or unavailable local storage
  }
  return new Set();
}

function saveArchivedPaths() {
  try {
    const paths = state.notes
      .filter((note) => note.archived && !isExternalNote(note) && !isTrashed(note))
      .map((note) => logicalPath(note));
    localStorage.setItem(archivedStorageKey(), JSON.stringify(paths));
  } catch {
    // ignore unavailable local storage
  }
}

/** Legacy flags for a reviewed transfer into shared note metadata. */
export function getLegacyNoteFlags(): { pinnedPaths: string[]; archivedPaths: string[] } {
  try {
    const read = (key: string): string[] => {
      const value: unknown = JSON.parse(localStorage.getItem(key) ?? "[]");
      if (!Array.isArray(value) || !value.every((path) => typeof path === "string")) throw new Error("Invalid legacy flag list");
      return [...new Set(value as string[])];
    };
    return { pinnedPaths: read(pinnedStorageKey()), archivedPaths: read(archivedStorageKey()) };
  } catch {
    throw new Error("Legacy pin or archive state is unreadable. It was kept unchanged; restore it before preparing shared note metadata.");
  }
}

function saveNoteDisplayState() {
  savePinnedPaths();
  saveArchivedPaths();
}

// ---- external notes, persisted as absolute paths across vaults -------------

function loadExternalPaths(): string[] {
  try {
    const raw = localStorage.getItem(EXTERNAL_PATHS_KEY);
    if (raw) {
      const parsed: unknown = JSON.parse(raw);
      if (Array.isArray(parsed)) {
        return parsed.filter(
          (path): path is string => typeof path === "string",
        );
      }
    }
  } catch {
    // ignore malformed or unavailable storage
  }
  return [];
}

function saveExternalPaths() {
  try {
    localStorage.setItem(
      EXTERNAL_PATHS_KEY,
      JSON.stringify([...externalPathRegistry.values()]),
    );
  } catch {
    // ignore unavailable storage
  }
}

function registerExternalPath(path: string) {
  externalPathRegistry.set(normalizeFsPath(path), path);
}

function forgetExternalPath(path: string) {
  externalPathRegistry.delete(normalizeFsPath(path));
}

async function canonicalizeFsPath(path: string): Promise<string> {
  if (!isTauri()) return path;
  try {
    return await invoke<string>("canonicalize_path", { path });
  } catch {
    return path;
  }
}

function externalFileName(path: string): string {
  return path.split(/[\\/]/).pop() || "Untitled.md";
}

async function readExternalNote(path: string): Promise<Note> {
  const [content, info] = await Promise.all([readTextFile(path), stat(path)]);
  return {
    id: crypto.randomUUID(),
    path: externalFileName(path),
    externalPath: path,
    content,
    pinned: false,
    archived: false,
    createdAt: (info.birthtime ?? info.mtime ?? new Date()).toISOString(),
    updatedAt: (info.mtime ?? new Date()).toISOString(),
  };
}

interface ImportedExternalImages {
  content: string;
  copiedPaths: string[];
  sourcePaths: string[];
}

function externalImageAbsolutePath(notePath: string, imagePath: string): string | null {
  if (!imagePath || imagePath.startsWith("#")) return null;
  const withoutSuffix = imagePath.replace(/[?#].*$/, "");
  let decoded: string;
  try {
    decoded = decodeURIComponent(withoutSuffix);
  } catch {
    return null;
  }
  if (/^(?:[\\/]|[a-z]:[\\/])/i.test(decoded)) return decoded;
  if (/^[a-z][a-z0-9+.-]*:/i.test(decoded)) return null;
  const normalizedNotePath = notePath.replace(/\\/g, "/");
  const separator = normalizedNotePath.lastIndexOf("/");
  const directory = separator < 0 ? "" : normalizedNotePath.slice(0, separator);
  return `${directory}/${decoded}`;
}

function encodeVaultImagePath(path: string): string {
  return encodeURI(path).replace(/#/g, "%23").replace(/\?/g, "%3F");
}

async function importExternalNoteImages(
  note: Note,
): Promise<ImportedExternalImages> {
  if (!note.externalPath || !state.location || !backend || !isTauri()) {
    return { content: note.content, copiedPaths: [], sourcePaths: [] };
  }
  const references = markdownImageReferences(note.content);
  if (!references.length) {
    return { content: note.content, copiedPaths: [], sourcePaths: [] };
  }

  await backend.mkDir(IMAGE_DIR);
  const importedBySource = new Map<string, string>();
  const replacements = new Map<number, string>();
  const copiedPaths: string[] = [];
  const sourcePaths: string[] = [];

  try {
    for (const reference of references) {
      const candidate = externalImageAbsolutePath(note.externalPath, reference.path);
      if (!candidate) continue;
      let source: string;
      try {
        source = await canonicalizeFsPath(candidate);
        const info = await stat(source);
        if (!info.isFile) continue;
      } catch {
        continue;
      }

      const key = normalizeFsPath(source);
      let target = importedBySource.get(key);
      if (!target) {
        const existingVaultPath = pathInsideRoot(state.location, source);
        if (existingVaultPath) {
          target = existingVaultPath;
        } else {
          target = await invoke<string>("copy_file_into_vault", {
            source,
            root: state.location,
            relativeDirectory: IMAGE_DIR,
            fileName: fileNameFromPath(source),
          });
          copiedPaths.push(target);
          sourcePaths.push(source);
        }
        importedBySource.set(key, target);
      }
      replacements.set(reference.start, encodeVaultImagePath(target));
    }
  } catch (error) {
    await Promise.all(copiedPaths.map((path) => backend?.removeFile(path).catch(() => {})));
    throw error;
  }

  return {
    content: replaceMarkdownImageReferences(note.content, replacements, references),
    copiedPaths,
    sourcePaths,
  };
}

async function rollbackImportedExternalImages(paths: string[]) {
  await Promise.all(paths.map((path) => backend?.removeFile(path).catch(() => {})));
}

async function loadExternalNotes(): Promise<Note[]> {
  for (const path of loadExternalPaths()) registerExternalPath(path);
  const paths = [...externalPathRegistry.values()];
  const distinctPaths = new Map<string, string>();
  let registryChanged = false;
  for (const path of paths) {
    const canonicalPath = await canonicalizeFsPath(path);
    distinctPaths.set(normalizeFsPath(canonicalPath), canonicalPath);
    if (canonicalPath !== path) {
      forgetExternalPath(path);
      registerExternalPath(canonicalPath);
      registryChanged = true;
    }
  }
  if (registryChanged) saveExternalPaths();
  const loaded = await Promise.all(
    [...distinctPaths.values()].map(async (path) => {
      try {
        return await readExternalNote(path);
      } catch {
        return null;
      }
    }),
  );
  return loaded.filter((note): note is Note => note !== null);
}

async function loadSavedLinkPaths(fromBackend: VaultBackend): Promise<string[]> {
  try {
    const parsed: unknown = JSON.parse(
      await fromBackend.readText(SAVED_LINKS_INDEX_PATH),
    );
    if (!Array.isArray(parsed)) return [];
    return [
      ...new Set(
        parsed.filter(
          (path): path is string =>
            typeof path === "string" &&
            path.startsWith(`${SAVED_LINKS_DIR}/`),
        ),
      ),
    ];
  } catch {
    return [];
  }
}

async function saveSavedLinkPaths(paths: string[]): Promise<void> {
  if (!backend) return;
  await backend.write(SAVED_LINKS_INDEX_PATH, JSON.stringify(paths, null, 2));
}

async function loadSavedLinkNotes(fromBackend: VaultBackend): Promise<Note[]> {
  const paths = await loadSavedLinkPaths(fromBackend);
  const loaded = await Promise.all(
    paths.map(async (path) => {
      try {
        const file = fromBackend.loadFiles
          ? (await fromBackend.loadFiles([path]))[0]
          : {
              path,
              content: await fromBackend.readText(path),
              updatedAt: new Date().toISOString(),
            };
        if (!file || !getLinkHubReference(file.content)) return null;
        return noteFromVaultFile(
          file,
          new Set(),
          new Set(),
        );
      } catch {
        return null;
      }
    }),
  );
  const notes = loaded.filter((note): note is Note => note !== null);
  if (notes.length !== paths.length) {
    await saveSavedLinkPaths(notes.map((note) => note.path));
  }
  return notes;
}

// ---- vault lifecycle -------------------------------------------------------

const SCHEMAS_PATH = ".zerus/properties.json";

async function loadSchemas(
  fromBackend: VaultBackend,
): Promise<PropertySchemas> {
  try {
    const raw = await fromBackend.readText(SCHEMAS_PATH);
    const parsed = JSON.parse(raw) as PropertySchemas;
    if (!parsed || typeof parsed !== "object") return {};
    return parsed;
  } catch {
    return {}; // missing or unreadable — start empty
  }
}

const TYPE_ICONS_PATH = ".zerus/type-icons.json";
const TYPE_VIEWS_PATH = ".zerus/views.json";
const SAVED_TYPE_VIEWS_PATH = ".zerus/saved-views.json";
const FILE_LOCATIONS_PATH = ".zerus/file-locations.json";

async function loadTypeIcons(fromBackend: VaultBackend): Promise<TypeIcons> {
  try {
    const raw = await fromBackend.readText(TYPE_ICONS_PATH);
    const parsed = JSON.parse(raw) as TypeIcons;
    if (!parsed || typeof parsed !== "object") return {};
    // Keep current Tabler values and legacy emoji; drop obsolete Lucide names.
    const typeIcons: TypeIcons = {};
    for (const [key, value] of Object.entries(parsed)) {
      if (isTypeIconValue(value)) typeIcons[key] = value;
    }
    return typeIcons;
  } catch {
    return {}; // missing or unreadable — start empty
  }
}

async function readNoteDefaultsText(fromBackend: VaultBackend): Promise<string | null> {
  try {
    return await fromBackend.readText(NOTE_DEFAULTS_PATH);
  } catch {
    return null; // missing or unreadable — treated as absent
  }
}

async function loadNoteDefaultFolder(
  fromBackend: VaultBackend,
): Promise<string[] | null> {
  return parseDefaultFolder(await readNoteDefaultsText(fromBackend));
}

async function loadTypeViews(
  fromBackend: VaultBackend,
): Promise<TypeViewConfigs> {
  try {
    return normalizeTypeViewConfigs(
      JSON.parse(await fromBackend.readText(TYPE_VIEWS_PATH)),
    );
  } catch {
    return {};
  }
}

async function loadSavedTypeViews(
  fromBackend: VaultBackend,
): Promise<SavedTypeViews> {
  try {
    return normalizeSavedTypeViews(
      JSON.parse(await fromBackend.readText(SAVED_TYPE_VIEWS_PATH)),
    );
  } catch {
    return {};
  }
}

async function loadFileLocations(
  fromBackend: VaultBackend,
): Promise<FileLocationDefinition[]> {
  try {
    return parseFileLocations(await fromBackend.readText(FILE_LOCATIONS_PATH));
  } catch {
    return [];
  }
}

interface StartupCachedNote {
  id: string;
  path: string;
  title: string;
  snippet: string;
  pinned: boolean;
  archived: boolean;
  createdAt?: string;
  updatedAt: string;
  /** Full content is retained when space permits so a note opens immediately. */
  content?: string;
}

interface StartupVaultCache {
  // Legacy indexes remain useful, but their bodies must be reloaded.
  version: 2;
  savedAt?: number;
  location: string;
  notes: StartupCachedNote[];
  extraTypes: string[][];
  schemas: PropertySchemas;
  typeIcons: TypeIcons;
  typeViews?: TypeViewConfigs;
  savedTypeViews?: SavedTypeViews;
  fileLocations: FileLocationDefinition[];
}

function startupCacheKey(location: string): string {
  return `${STARTUP_CACHE_KEY_PREFIX}${location}`;
}

function normalizeStartupCache(value: unknown, location: string): StartupVaultCache | null {
  if (!value || typeof value !== "object") return null;
  const parsed = value as Omit<Partial<StartupVaultCache>, "version"> & { version?: number };
  if ((parsed.version !== 1 && parsed.version !== 2) || parsed.location !== location ||
      !Array.isArray(parsed.notes) || !Array.isArray(parsed.extraTypes)) return null;
  const cache = parsed as StartupVaultCache;
  // A version-1 body may actually be a list snippet. Preserve navigation without
  // ever exposing that body to the editor or writing it back to the vault.
  return parsed.version === 1
    ? { ...cache, version: 2, notes: cache.notes.map(({ content: _content, ...note }) => note) }
    : cache;
}

async function loadStartupCache(location: string, onLateCache?: (cache: StartupVaultCache) => void): Promise<StartupVaultCache | null> {
  let local: StartupVaultCache | null = null;
  try {
    const parsed: unknown = JSON.parse(
      localStorage.getItem(startupCacheKey(location)) ?? "null",
    );
    local = normalizeStartupCache(parsed, location);
  } catch {
    // The small fallback cache is optional.
  }
  const pending = readLargeStartupCache<StartupVaultCache>(startupCacheKey(location))
    .then((value) => normalizeStartupCache(value, location));
  let timedOut = false;
  const persistent = await withTimeout(pending, 1_500, "Startup cache is unavailable.")
    .catch(() => { timedOut = true; return null; });
  if (timedOut) void pending.then((cache) => {
    if (cache) onLateCache?.(cache);
  }).catch(() => undefined);
  if (!persistent) return local;
  if (!local) return persistent;
  const [newer, older] = (persistent.savedAt ?? 0) >= (local.savedAt ?? 0)
    ? [persistent, local] : [local, persistent];
  const olderByPath = new Map<string, StartupCachedNote>(older.notes.map((note) => [note.path, note]));
  return { ...newer, notes: newer.notes.map((note) => {
    const other = olderByPath.get(note.path);
    return note.content === undefined && other?.updatedAt === note.updatedAt && other.id === note.id
      ? { ...note, content: other.content } : note;
  }) };
}

function cachedNotePlaceholder(note: StartupCachedNote): Note {
  return {
    id: note.id,
    path: note.path,
    content: note.content ?? `# ${note.title}\n\n${note.snippet}`,
    pinned: note.pinned,
    archived: note.archived,
    createdAt: note.createdAt ?? note.updatedAt,
    updatedAt: note.updatedAt,
  };
}

function saveStartupCache(
  location: string,
  notes: Note[],
  extraTypes: string[][],
  schemas: PropertySchemas,
  typeIcons: TypeIcons,
  typeViews: TypeViewConfigs,
  savedTypeViews: SavedTypeViews,
  fileLocations: FileLocationDefinition[],
  loadingNoteIds: ReadonlySet<string> = new Set(),
  priorityNoteId?: string,
) {
  const cachedNotes = notes
    .filter((note) => !isExternalNote(note) && !isManagedSavedLink(note))
    .map<StartupCachedNote>((note) => ({
      id: note.id,
      path: note.path,
      title: noteTitle(note),
      snippet: noteSnippet(note),
      pinned: note.pinned,
      archived: note.archived === true,
      createdAt: note.createdAt ?? note.updatedAt,
      updatedAt: note.updatedAt,
      content: loadingNoteIds.has(note.id) ? undefined : note.content,
    }))
    .sort((left, right) => {
      if (left.pinned !== right.pinned) return left.pinned ? -1 : 1;
      return right.updatedAt.localeCompare(left.updatedAt);
    });
  const cache: StartupVaultCache = {
    version: 2,
    savedAt: Date.now(),
    location,
    notes: cachedNotes,
    extraTypes,
    schemas,
    typeIcons,
    typeViews,
    savedTypeViews,
    fileLocations,
  };
  if (hasLargeStartupCache()) {
    void writeLargeStartupCache(startupCacheKey(location), cache).catch(() => undefined);
  }
  try {
    // Recently opened full bodies remain available even when IndexedDB is slow.
    const fallback = hasLargeStartupCache()
      ? { ...cache, notes: compactStartupNotes(cache.notes, priorityNoteId) }
      : cache;
    try {
      localStorage.setItem(startupCacheKey(location), JSON.stringify(fallback));
    } catch {
      // Preserve the list even if the device cannot fit any full bodies.
      localStorage.setItem(startupCacheKey(location), JSON.stringify({
        ...cache, notes: compactStartupNotes(cache.notes, undefined, 0),
      }));
    }
  } catch {
    // The startup index is an optional speed-up and can always be rebuilt.
  }
}

function vaultCacheIdentity(target: VaultBackend): string {
  return target.cacheIdentity ?? target.location;
}

function saveCurrentStartupCache(priorityNoteId?: string) {
  if (!backend || backend.kind === "browser" || state.status !== "ready") return;
  saveStartupCache(
    vaultCacheIdentity(backend),
    state.notes,
    state.extraTypes,
    state.schemas,
    state.typeIcons,
    state.typeViews,
    state.savedTypeViews,
    state.fileLocations,
    state.loadingNoteIds,
    priorityNoteId,
  );
}

function noteFromVaultFile(
  file: Awaited<ReturnType<DesktopVault["loadFile"]>>,
  pinnedPaths: Set<string>,
  archivedPaths: Set<string>,
  existingId?: string,
): Note {
  const metadata = readZerusMetadata(file.content, { pinned: pinnedPaths.has(file.path), archived: archivedPaths.has(file.path) });
  return {
    id: metadata.id ?? existingId ?? crypto.randomUUID(),
    path: file.path,
    content: file.content,
    pinned: metadata.pinned,
    archived: metadata.archived,
    createdAt: file.createdAt ?? file.updatedAt,
    updatedAt: file.updatedAt,
  };
}

function summarizeMobileEntries(entries: VaultFileEntry[]) {
  const typeNoteCounts: Record<string, number> = {};
  let totalNoteCount = 0;
  for (const entry of entries) {
    if (
      entry.path.startsWith(`${TRASH_DIR}/`) ||
      entry.path === "assets" ||
      entry.path.startsWith("assets/")
    ) {
      continue;
    }
    totalNoteCount += 1;
    const key = entry.path
      .split("/")
      .slice(0, -1)
      .slice(0, MAX_TYPE_DEPTH)
      .join("/");
    if (key) typeNoteCounts[key] = (typeNoteCounts[key] ?? 0) + 1;
  }
  return { totalNoteCount, typeNoteCounts };
}

function isPageableMobileEntry(entry: VaultFileEntry): boolean {
  return (
    !entry.path.startsWith(`${TRASH_DIR}/`) &&
    entry.path !== "assets" &&
    !entry.path.startsWith("assets/")
  );
}

function sortMobileEntries() {
  mobileNoteEntries.sort(
    (a, b) =>
      new Date(b.updatedAt).getTime() - new Date(a.updatedAt).getTime() ||
      a.path.localeCompare(b.path),
  );
}

function updateMobileEntry(previousPath: string, nextPath: string, updatedAt: string) {
  if (!state.isNotePaginationEnabled) return;
  const entry = mobileNoteEntries.find((candidate) => candidate.path === previousPath);
  if (entry) {
    entry.path = nextPath;
    entry.updatedAt = updatedAt;
  } else if (isPageableMobileEntry({ path: nextPath, updatedAt })) {
    mobileNoteEntries.push({ path: nextPath, updatedAt });
  }
  mobileNoteEntries = mobileNoteEntries.filter(isPageableMobileEntry);
  sortMobileEntries();
}

function removeMobileEntry(path: string) {
  if (!state.isNotePaginationEnabled) return;
  mobileNoteEntries = mobileNoteEntries.filter((entry) => entry.path !== path);
}

function loadedMobilePaths(): Set<string> {
  return new Set(
    state.notes.filter((note) => !isExternalNote(note)).map((note) => note.path),
  );
}

async function loadVault(nextBackend: VaultBackend) {
  const generation = ++vaultLoadGeneration;
  const isCurrentLoad = () => generation === vaultLoadGeneration;
  mobileDiagnostic("store.vault.load.started", {
    kind: nextBackend.kind,
    location: nextBackend.location,
  });
  stopWatchingDesktopVault();
  backend = nextBackend;
  mobileNoteEntries = [];
  mobileNoteLoad = null;
  clearImageUrlCache();
  pendingStartupNoteLoads.clear();
  startupEditedNoteIds.clear();
  legacyDefaultNoteFolder = loadLegacyDefaultNoteType(nextBackend.location);
  setState({
    status: "loading",
    location: nextBackend.location,
    isDesktop: nextBackend.kind === "desktop",
    notes: [],
    trashedImages: [],
    trashedRevisions: [],
    revisionVersion: state.revisionVersion + 1,
    totalNoteCount: 0,
    typeNoteCounts: {},
    isNotePaginationEnabled: false,
    hasMoreNotes: false,
    isLoadingMoreNotes: false,
    extraTypes: [],
    schemas: {},
    typeIcons: {},
    noteDefaultFolder: null,
    typeViews: {},
    savedTypeViews: {},
    fileLocations: [],
    busyNoteIds: new Set(),
    unsavedExternalCloseId: null,
    loadingNoteIds: new Set(),
    isRefreshing: false,
    conflicts: {},
    propertiesPaneLayout: DEFAULT_PROPERTIES_PANE_LAYOUT,
    propertiesPaneLayoutSaving: false,
    propertiesPaneLayoutError: null,
    historySettings: DEFAULT_HISTORY_SETTINGS,
    historyError: null,
    error: null,
  });
  try {
    const cacheIdentity = vaultCacheIdentity(nextBackend);
    const startupCache = nextBackend.kind === "browser"
      ? null
      : await loadStartupCache(cacheIdentity, (cache) => {
          if (!isCurrentLoad() || state.status !== "ready") return;
          const byPath = new Map(cache.notes.map((note) => [note.path, note]));
          const loadingNoteIds = new Set(state.loadingNoteIds);
          const notes = state.notes.map((note) => {
            const cached = byPath.get(note.path);
            if (!loadingNoteIds.has(note.id) || cached?.content === undefined ||
                cached.id !== note.id || cached.updatedAt !== note.updatedAt) return note;
            loadingNoteIds.delete(note.id);
            return { ...note, content: cached.content };
          });
          if (loadingNoteIds.size !== state.loadingNoteIds.size) setState({ notes, loadingNoteIds });
        });
    if (!isCurrentLoad()) return;
    if (startupCache) {
      const cachedNotes = startupCache.notes.map(cachedNotePlaceholder);
      setState({
        status: "ready",
        notes: cachedNotes,
        extraTypes: startupCache.extraTypes,
        schemas: startupCache.schemas,
        typeIcons: startupCache.typeIcons,
        typeViews: normalizeTypeViewConfigs(startupCache.typeViews),
        savedTypeViews: normalizeSavedTypeViews(startupCache.savedTypeViews),
        fileLocations: startupCache.fileLocations,
        loadingNoteIds: new Set(
          startupCache.notes
            .filter((note) => note.content === undefined)
            .map((note) => note.id),
        ),
        isRefreshing: true,
      });
    }
    const pinned = loadPinnedPaths();
    const archived = loadArchivedPaths();
    const applyPriorityFiles = (
      files: Awaited<ReturnType<DesktopVault["loadAll"]>>,
    ) => {
      if (!isCurrentLoad() || files.length === 0) return;
      const existingByPath = new Map(
        state.notes.map((note) => [note.path, note] as const),
      );
      const loadedByPath = new Map(
        files.map((file) => {
          const existing = existingByPath.get(file.path);
          if (existing && startupEditedNoteIds.has(existing.id)) {
            return [file.path, existing] as const;
          }
          const note = noteFromVaultFile(file, pinned, archived, existing?.id);
          diskSnapshots.set(note.id, file.content);
          return [file.path, note] as const;
        }),
      );
      const notes = state.notes.length
        ? [
            ...state.notes.map((note) => loadedByPath.get(note.path) ?? note),
            ...[...loadedByPath.values()].filter(
              (note) => !existingByPath.has(note.path),
            ),
          ]
        : [...loadedByPath.values()];
      const loadedIds = new Set([...loadedByPath.values()].map((note) => note.id));
      const loadingNoteIds = new Set(state.loadingNoteIds);
      for (const id of loadedIds) loadingNoteIds.delete(id);
      setState({
        status: "ready",
        notes,
        loadingNoteIds,
        isRefreshing: true,
      });
    };
    const priorityPaths = startupCache?.notes
      .filter(
        (note) =>
          !note.archived && !note.path.startsWith(`${TRASH_DIR}/`),
      )
      .map((note) => note.path);
    const canPage =
      nextBackend.kind === "mobile" &&
      nextBackend.listNoteEntries !== undefined &&
      nextBackend.loadFiles !== undefined;
    const readForStartup = <T>(operation: Promise<T>): Promise<T> =>
      nextBackend.kind === "mobile"
        ? withTimeout(operation, 60_000, "The vault is taking too long to respond. Check your connection and that the folder is available, then retry.")
        : operation;
    const [
      noteSource,
      savedLinkNotes,
      schemas,
      dirs,
      typeIcons,
      typeViews,
      savedTypeViews,
      fileLocations,
      propertiesPaneLayout,
      historySettings,
      trashedImages,
      trashedRevisions,
      noteDefaultFolder,
    ] = await readForStartup(Promise.all([
      canPage
        ? nextBackend.listNoteEntries!()
        : nextBackend instanceof DesktopVault
        ? nextBackend.loadAll({
            priorityPaths,
            onPriorityLoaded: applyPriorityFiles,
          })
        : nextBackend.loadAll(),
      loadSavedLinkNotes(nextBackend),
      loadSchemas(nextBackend),
      nextBackend.listDirs(),
      loadTypeIcons(nextBackend),
      loadTypeViews(nextBackend),
      loadSavedTypeViews(nextBackend),
      loadFileLocations(nextBackend),
      loadPropertiesPaneLayout(nextBackend),
      loadHistorySettings(nextBackend),
      loadTrashedImages(nextBackend),
      listTrashedRevisions(nextBackend).catch((error) => {
        reportError("load revision Trash", error);
        return [];
      }),
      loadNoteDefaultFolder(nextBackend),
    ]));
    if (!isCurrentLoad()) return;
    if (canPage) {
      mobileNoteEntries = (noteSource as VaultFileEntry[]).filter(isPageableMobileEntry);
    }
    const driveDrafts = nextBackend instanceof GoogleDriveVault ? nextBackend.drafts() : {};
    const cachedNotesByPath = new Map(
      startupCache?.notes.map((note) => [note.path, note] as const) ?? [],
    );
    const cachedFiles = canPage
      ? mobileNoteEntries.flatMap((entry) => {
          const candidate = cachedNotesByPath.get(entry.path);
          const cached = candidate?.updatedAt === entry.updatedAt && candidate.content !== undefined
            ? candidate
            : undefined;
          return cached
            ? [{
                path: entry.path,
                content: cached.content as string,
                createdAt: entry.createdAt,
                updatedAt: entry.updatedAt,
              }]
            : [];
        })
      : [];
    const cachedFilePaths = new Set(cachedFiles.map((file) => file.path));
    const initialMobilePaths = canPage
      ? [...new Set([
          ...mobileNoteEntries.slice(0, 12).map((entry) => entry.path),
          ...mobileNoteEntries.filter((entry) => driveDrafts[entry.path]).map((entry) => entry.path),
        ])]
      : [];
    const files = canPage
      ? [
          ...cachedFiles,
          ...await withTimeout(nextBackend.loadFiles!(
            initialMobilePaths.filter((path) => !cachedFilePaths.has(path)),
          ), 60_000, "Downloading notes is taking too long. Check your connection, then retry."),
        ]
      : (noteSource as VaultFile[]);
    if (!isCurrentLoad()) return;
    const vaultNotes: Note[] = files.map((file) => {
      const edited = state.notes.find(
        (note) =>
          note.path === file.path && startupEditedNoteIds.has(note.id),
      );
      const loaded = noteFromVaultFile(file, pinned, archived, edited?.id);
      return edited
        ? {
            ...loaded,
            content: edited.content,
            pinned: edited.pinned,
            archived: edited.archived,
            updatedAt: edited.updatedAt,
          }
        : loaded;
    });
    let externalNotes =
      nextBackend.kind === "browser" ? [] : await loadExternalNotes();
    if (!isCurrentLoad()) return;
    if (externalNotes.length) {
      const vaultPaths = new Set(
        await Promise.all(
          vaultNotes.map(async (note) =>
            normalizeFsPath(
              await canonicalizeFsPath(
                noteAbsolutePath(note, nextBackend.location) ?? "",
              ),
            ),
          ),
        ),
      );
      if (!isCurrentLoad()) return;
      const duplicates = externalNotes.filter((note) =>
        vaultPaths.has(normalizeFsPath(note.externalPath as string)),
      );
      for (const note of duplicates) {
        forgetExternalPath(note.externalPath as string);
      }
      if (duplicates.length) saveExternalPaths();
      externalNotes = externalNotes.filter(
        (note) => !vaultPaths.has(normalizeFsPath(note.externalPath as string)),
      );
    }
    // Attachment storage folders and their children are not note types.
    const extraTypes = dirs
      .filter(isNoteTypeDirectory)
      .map((dir) => dir.split("/").slice(0, MAX_TYPE_DEPTH));
    let loadedNotes = [...externalNotes, ...savedLinkNotes, ...vaultNotes];
    const mobileSummary = canPage
      ? summarizeMobileEntries(mobileNoteEntries)
      : { totalNoteCount: vaultNotes.filter((note) => !isTrashed(note)).length, typeNoteCounts: {} };
    const restoredSession =
      nextBackend.kind === "desktop"
        ? restoreDesktopConflicts(nextBackend.location, loadedNotes)
        : { notes: loadedNotes, conflicts: {} };
    loadedNotes = restoredSession.notes;
    // A startup edit may have been saved while the scan still held older file
    // contents. Preserve that verified save as the baseline for the next edit.
    const snapshotsDuringLoad = new Map(diskSnapshots);
    diskSnapshots.clear();
    for (const note of loadedNotes) {
      const restoredConflict = restoredSession.conflicts[note.id];
      if (restoredConflict) {
        if (restoredConflict.diskContent !== null) {
          diskSnapshots.set(note.id, restoredConflict.diskContent);
        }
        continue;
      }
      if (startupEditedNoteIds.has(note.id)) {
        const diskFile = files.find((file) => file.path === note.path);
        const snapshot = snapshotsDuringLoad.get(note.id) ?? diskFile?.content;
        if (snapshot !== undefined) diskSnapshots.set(note.id, snapshot);
      } else {
        diskSnapshots.set(note.id, note.content);
      }
    }
    if (nextBackend instanceof GoogleDriveVault) {
      for (const [path, draft] of Object.entries(driveDrafts)) {
        let note = loadedNotes.find((candidate) => candidate.path === path && !candidate.externalPath);
        const remoteContent = note?.content ?? null;
        if (remoteContent === draft.content) { nextBackend.clearDraft(path, draft.content); continue; }
        if (!note) {
          note = noteFromVaultFile({ path, content: draft.content, updatedAt: new Date().toISOString() }, pinned, archived);
          loadedNotes.push(note);
        }
        note.content = draft.content;
        if (draft.snapshot !== undefined) diskSnapshots.set(note.id, draft.snapshot);
        if (remoteContent !== (draft.snapshot ?? null)) {
          restoredSession.conflicts[note.id] = { noteId: note.id, currentContent: draft.content, diskContent: remoteContent, diskPath: path, kind: remoteContent === null ? "deleted" : "modified" };
        } else startupEditedNoteIds.add(note.id);
      }
    }
    const editedIds = [...startupEditedNoteIds].filter((id) =>
      loadedNotes.some((note) => note.id === id),
    );
    const recoveredSchemas = recoverLegacyMovedRelations(loadedNotes, schemas);
    setState({
      status: "ready",
      notes: loadedNotes,
      totalNoteCount: mobileSummary.totalNoteCount,
      typeNoteCounts: mobileSummary.typeNoteCounts,
      isNotePaginationEnabled: canPage,
      hasMoreNotes: canPage && files.length < mobileNoteEntries.length,
      isLoadingMoreNotes: false,
      extraTypes,
      schemas: recoveredSchemas,
      typeIcons,
      noteDefaultFolder,
      typeViews,
      savedTypeViews,
      fileLocations,
      propertiesPaneLayout,
      historySettings,
      trashedImages,
      trashedRevisions,
      conflicts: restoredSession.conflicts,
      loadingNoteIds: new Set(),
      isRefreshing: false,
    });
    void migrateLegacyDefaultNoteType(nextBackend, isCurrentLoad);
    stabilizeVaultLinks();
    migrateLegacyRelations();
    promoteLocalFileHubs();
    startupEditedNoteIds.clear();
    for (const id of editedIds) {
      pendingFlush.set(
        id,
        setTimeout(() => void flushNote(id), FLUSH_DELAY_MS),
      );
    }
    if (nextBackend.kind !== "browser") {
      saveStartupCache(
        cacheIdentity,
        vaultNotes,
        extraTypes,
        state.schemas,
        typeIcons,
        typeViews,
        savedTypeViews,
        fileLocations,
      );
    }
    if (nextBackend.kind === "desktop") {
      void watchDesktopVault(nextBackend.location);
      void invoke("cli_register_vault", {
        vaultPath: nextBackend.location,
      }).catch((error) => reportError("register vault with CLI", error));
    }
    if (recoveredSchemas !== schemas && state.schemas === recoveredSchemas) {
      void nextBackend
        .write(SCHEMAS_PATH, JSON.stringify(recoveredSchemas, null, 2))
        .catch((error) => reportError("repair moved relation definitions", error));
    }
    mobileDiagnostic("store.vault.load.resolved", {
      notes: loadedNotes.length,
      directories: dirs.length,
    });
    if (canPage && state.hasMoreNotes) {
      // Complete the warm cache without delaying the first usable screen.
      setTimeout(() => void loadAllNotes(), 0);
    }
    void drainDesktopOpenPaths();
  } catch (error) {
    if (!isCurrentLoad()) return;
    mobileDiagnostic("store.vault.load.failed", { error });
    if (nextBackend.kind === "mobile" && state.status === "ready" && state.isRefreshing) {
      // Cached notes remain usable if a cloud provider stalls during refresh.
      // The regular mobile sync will retry when the provider becomes available.
      setState({ isRefreshing: false });
      reportError("refresh vault", error);
      return;
    }
    setState({
      status: "error",
      loadingNoteIds: new Set(),
      isRefreshing: false,
      error: String(error),
    });
  }
}

async function loadNextMobileNoteBatch(limit = MOBILE_NOTE_PAGE_SIZE): Promise<void> {
  if (
    !backend?.loadFiles ||
    backend.kind !== "mobile" ||
    state.status !== "ready"
  ) return;
  if (mobileNoteLoad) return mobileNoteLoad;
  const loadedPaths = loadedMobilePaths();
  const paths = mobileNoteEntries
    .filter((entry) => !loadedPaths.has(entry.path))
    .slice(0, limit)
    .map((entry) => entry.path);
  if (!paths.length) {
    setState({ hasMoreNotes: false, isLoadingMoreNotes: false });
    return;
  }
  setState({ isLoadingMoreNotes: true });
  mobileNoteLoad = (async () => {
    try {
      const files = await backend!.loadFiles!(paths);
      const pinned = loadPinnedPaths();
      const archived = loadArchivedPaths();
      const existingPaths = loadedMobilePaths();
      const added = files
        .filter((file) => !existingPaths.has(file.path))
        .map((file) => noteFromVaultFile(file, pinned, archived));
      for (const note of added) diskSnapshots.set(note.id, note.content);
      const notes = [...state.notes, ...added].sort(
        (a, b) => new Date(b.updatedAt).getTime() - new Date(a.updatedAt).getTime(),
      );
      const afterPaths = new Set(notes.map((note) => note.path));
      const hasMoreNotes = mobileNoteEntries.some(
        (entry) => !afterPaths.has(entry.path),
      );
      setState({
        notes,
        hasMoreNotes,
        isLoadingMoreNotes: false,
      });
      stabilizeVaultLinks();
      migrateLegacyRelations();
      if (!hasMoreNotes) saveCurrentStartupCache();
    } catch (error) {
      setState({ isLoadingMoreNotes: false });
      reportError("load more notes", error);
    } finally {
      mobileNoteLoad = null;
    }
  })();
  return mobileNoteLoad;
}

export async function loadMoreNotes(): Promise<void> {
  await loadNextMobileNoteBatch();
}

/** Loads remaining mobile note bodies so content search and local retrieval are complete. */
export async function loadAllNotes(): Promise<boolean> {
  while (state.hasMoreNotes) {
    const loadedBefore = loadedMobilePaths().size;
    await loadNextMobileNoteBatch(MOBILE_NOTE_PAGE_SIZE);
    if (loadedMobilePaths().size === loadedBefore) break;
  }
  return !state.hasMoreNotes;
}

export function initStore() {
  if (initialized) return;
  initialized = true;
  if (isTauri()) {
    if (isIOSRuntime()) {
      installMobileFileSync();
      void restoreMobileStartup();
      return;
    }
    installDesktopCloseHook();
    installDesktopOpenHook();
    installDesktopFileSync();
    const saved = localStorage.getItem(VAULT_PATH_KEY);
    if (saved) {
      rememberDesktopVault(saved);
      void loadVault(new DesktopVault(saved));
    } else {
      setState({ status: "pick-vault", isDesktop: true });
    }
  } else {
    void loadVault(new BrowserVault());
  }
}

async function restoreMobileStartup(): Promise<void> {
  setState({ status: "loading", error: null });
  try {
    const drive = savedDriveVault();
    if (drive) {
      await loadVault(new GoogleDriveVault(drive));
      return;
    }
    const saved = await withTimeout(restoreMobileVaultFolder(), 30_000,
      "The saved folder is not responding. Check that it is available in Files, then retry.");
    if (saved) {
      const restored = await withTimeout(MobileFolderVault.restore(saved.url, saved.name), 30_000,
        "The saved folder is taking too long to open. Check that it is available in Files, then retry.");
      await loadVault(restored);
      return;
    }
    const localVault = await withTimeout(MobileVault.restore(), 30_000,
      "On-device storage is taking too long to open. Retry opening your notes.");
    if (localVault) await loadVault(localVault);
    else setState({ status: "pick-vault", location: null, error: null });
  } catch (error) {
    // Keep the saved folder selection so a temporary provider outage is retryable.
    setState({ status: "error", error: String(error) });
  }
}

function isIOSRuntime(): boolean {
  return isTauri() && /iPhone|iPad|iPod/i.test(navigator.userAgent);
}

async function canChangeMobileVault(): Promise<boolean> {
  return !backend || (await flushAll());
}

export async function prepareGoogleDriveConnection(): Promise<boolean> {
  // Reauthorization must remain reachable when an expired token blocks pending saves.
  return isIOSRuntime() && (backend instanceof GoogleDriveVault || await canChangeMobileVault());
}

export async function openGoogleDriveVault(selection: DriveVaultSelection): Promise<boolean> {
  if (!isIOSRuntime() || !(await canChangeMobileVault())) return false;
  const vault = new GoogleDriveVault(selection);
  await vault.validate();
  await loadVault(vault);
  if (state.status !== "ready") return false;
  saveDriveVault(selection);
  return true;
}

export async function locateMobileVault(): Promise<boolean> {
  if (!isIOSRuntime()) return false;
  mobileDiagnostic("store.locate.started");
  if (!(await canChangeMobileVault())) return false;
  try {
    const selected = await pickMobileVaultFolder();
    if (!selected) {
      mobileDiagnostic("store.locate.cancelled");
      return false;
    }
    mobileDiagnostic("store.locate.selection-received", { name: selected.name });
    const vault = await MobileFolderVault.locate(selected.url, selected.name);
    if (!vault) {
      await clearMobileVaultFolder();
      setState({
        status: backend ? state.status : "pick-vault",
        error: "Could not open that vault.",
      });
      return false;
    }
    await loadVault(vault);
    if (state.status === "ready") saveDriveVault(null);
    mobileDiagnostic("store.locate.completed", { status: state.status });
    return state.status === "ready";
  } catch (error) {
    setState({
      status: backend ? state.status : "pick-vault",
      error: `Could not open that vault: ${String(error)}`,
    });
    return false;
  }
}

export async function createMobileVaultAtLocation(): Promise<boolean> {
  if (!isIOSRuntime()) return false;
  if (!(await canChangeMobileVault())) return false;
  const selected = await pickMobileVaultFolder();
  if (!selected) return false;
  await loadVault(await MobileFolderVault.create(selected.url, selected.name));
  if (state.status === "ready") saveDriveVault(null);
  return state.status === "ready";
}

export async function createMobileVaultOnDevice(): Promise<boolean> {
  if (!isIOSRuntime()) return false;
  if (!(await canChangeMobileVault())) return false;
  await clearMobileVaultFolder();
  await loadVault(await MobileVault.open());
  if (state.status === "ready") saveDriveVault(null);
  return state.status === "ready";
}

export function getDesktopVaults(): DesktopVaultEntry[] {
  return loadDesktopVaults(state.location);
}

export function getDesktopVaultConflictCount(path: string): number {
  if (path === state.location) return Object.keys(state.conflicts).length;
  return suspendedDesktopConflicts.get(path)?.length ?? 0;
}

export async function switchDesktopVault(path: string): Promise<boolean> {
  if (!path || !isTauri() || isIOSRuntime()) return false;
  if (backend?.kind === "desktop" && state.location === path &&
      state.status === "ready" && !state.isRefreshing) return true;
  if (backend && !(await flushAll({ allowConflicts: true }))) return false;
  suspendCurrentDesktopConflicts();
  localStorage.setItem(VAULT_PATH_KEY, path);
  rememberDesktopVault(path);
  const nextBackend = new DesktopVault(path);
  await loadVault(nextBackend);
  return backend === nextBackend && state.status === "ready";
}

export async function chooseVaultFolder(): Promise<boolean> {
  const folder = await openDialog({
    directory: true,
    title: "Choose your Zerus vault folder",
  });
  if (typeof folder !== "string" || !folder) return false;
  return switchDesktopVault(folder);
}

export async function reloadVault() {
  if (!backend) {
    if (isIOSRuntime()) await restoreMobileStartup();
    return;
  }
  if (!(await flushAll())) return;
  await loadVault(backend);
}

/** Reconciles changes made outside Zerus when the app regains focus. */
export async function refreshVaultFromDisk() {
  if (backend?.kind === "mobile") await synchronizeMobileFiles();
  else await synchronizeDesktopFiles();
}

/** Notifies stores with files outside the note index when the vault changes. */
export function onDesktopVaultChanged(listener: () => void): () => void {
  desktopVaultChangeListeners.add(listener);
  return () => desktopVaultChangeListeners.delete(listener);
}

function relativePathKey(path: string): string {
  return normalizeFsPath(path);
}

const DESKTOP_SYNC_FALLBACK_MS = 60_000;
const DESKTOP_SYNC_DEBOUNCE_MS = 250;
const DESKTOP_WATCH_DEBOUNCE_MS = 500;

function notifyDesktopVaultChanged() {
  for (const listener of desktopVaultChangeListeners) listener();
}

function requestMobileFileSync() {
  if (
    document.visibilityState !== "visible" ||
    state.status !== "ready" ||
    backend?.kind !== "mobile"
  ) return;
  void synchronizeMobileFiles();
}

function installMobileFileSync() {
  if (mobileSyncTimer) return;
  mobileSyncTimer = setInterval(requestMobileFileSync, MOBILE_SYNC_INTERVAL_MS);
  window.addEventListener("focus", requestMobileFileSync);
  document.addEventListener("visibilitychange", requestMobileFileSync);
}

/**
 * Refreshes a mobile/iCloud/Drive vault incrementally. Unchanged notes stay in
 * memory; only new or modified bodies are read, so this is safe to run often.
 */
async function refreshSyncedRevisions(previous: Note[], targetBackend: VaultBackend): Promise<void> {
  const tokens = new Map(previous.map((note) => [note.id, getNoteProperties(note.content)[REVISION_TRANSACTION_KEY]]));
  const changed = state.notes.some((note) => tokens.get(note.id) !== getNoteProperties(note.content)[REVISION_TRANSACTION_KEY]);
  if (!changed) return;
  const trashedRevisions = await listTrashedRevisions(targetBackend);
  if (backend === targetBackend && !state.busyNoteIds.size) {
    setState({ trashedRevisions, revisionVersion: state.revisionVersion + 1 });
  }
}

export async function synchronizeMobileFiles() {
  if (
    state.busyNoteIds.size > 0 ||
    mobileSyncInFlight ||
    state.isRefreshing ||
    mobileNoteLoad ||
    state.status !== "ready" ||
    backend?.kind !== "mobile" ||
    !backend.listNoteEntries ||
    !backend.loadFiles ||
    pendingFlush.size > 0 ||
    inFlightFlush.size > 0 ||
    startupEditedNoteIds.size > 0
  ) return;

  mobileSyncInFlight = true;
  const activeBackend = backend;
  const revisionBasis = state.notes;
  try {
    const entries = (await activeBackend.listNoteEntries()).filter(isPageableMobileEntry);
    if (backend !== activeBackend || state.status !== "ready" || state.busyNoteIds.size) return;
    const entriesByPath = new Map(entries.map((entry) => [entry.path, entry] as const));
    const managedNotes = state.notes.filter(
      (note) => !isExternalNote(note) && !isManagedSavedLink(note),
    );
    const notesByPath = new Map(managedNotes.map((note) => [note.path, note] as const));
    const changedPaths = entries
      .filter((entry) => notesByPath.get(entry.path)?.updatedAt !== entry.updatedAt)
      .map((entry) => entry.path);
    const changedFiles = await activeBackend.loadFiles(changedPaths);
    if (backend !== activeBackend || state.status !== "ready" || state.busyNoteIds.size) return;

    const pinned = loadPinnedPaths();
    const archived = loadArchivedPaths();
    const changedByPath = new Map(changedFiles.map((file) => [file.path, file] as const));
    const refreshedNotes = entries.map((entry) => {
      const existing = notesByPath.get(entry.path);
      const changed = changedByPath.get(entry.path);
      if (!changed) return existing!;
      const note = noteFromVaultFile(changed, pinned, archived, existing?.id);
      diskSnapshots.set(note.id, note.content);
      return note;
    });
    for (const note of managedNotes) {
      if (!entriesByPath.has(note.path)) diskSnapshots.delete(note.id);
    }
    const retainedSpecialNotes = state.notes.filter(
      (note) => isExternalNote(note) || isManagedSavedLink(note),
    );
    const notes = [...retainedSpecialNotes, ...refreshedNotes].sort(
      (a, b) => new Date(b.updatedAt).getTime() - new Date(a.updatedAt).getTime(),
    );
    const summary = summarizeMobileEntries(entries);
    mobileNoteEntries = entries;
    sortMobileEntries();
    setState({
      notes,
      totalNoteCount: summary.totalNoteCount,
      typeNoteCounts: summary.typeNoteCounts,
      hasMoreNotes: false,
      isLoadingMoreNotes: false,
    });
    stabilizeVaultLinks();
    migrateLegacyRelations();
    saveCurrentStartupCache();
    await refreshPropertiesPaneLayout(activeBackend);
    await refreshSyncedRevisions(revisionBasis, activeBackend);
  } catch (error) {
    console.error("Zerus: failed to synchronize mobile files", error);
  } finally {
    mobileSyncInFlight = false;
  }
}

function desktopWatchEventIsRelevant(event: WatchEvent): boolean {
  if (typeof event.type === "object" && "access" in event.type) return false;
  return event.paths.some((path) => {
    const normalized = path.replace(/\\/g, "/").toLowerCase();
    const metadataIndex = normalized.lastIndexOf("/.zerus/");
    if (metadataIndex < 0) return true;
    const metadataPath = normalized.slice(metadataIndex + "/.zerus/".length);
    return (
      metadataPath === "properties-pane.json" ||
      metadataPath === "tasks.json" ||
      metadataPath === "file-locations.json"
    );
  });
}

function requestDesktopFileSync() {
  if (
    document.visibilityState !== "visible" ||
    state.status !== "ready" ||
    backend?.kind !== "desktop"
  ) {
    return;
  }
  if (desktopSyncDebounceTimer) clearTimeout(desktopSyncDebounceTimer);
  desktopSyncDebounceTimer = setTimeout(() => {
    desktopSyncDebounceTimer = null;
    notifyDesktopVaultChanged();
    if (desktopSyncInFlight) {
      desktopSyncRequested = true;
      return;
    }
    void synchronizeDesktopFiles();
  }, DESKTOP_SYNC_DEBOUNCE_MS);
}

function stopWatchingDesktopVault() {
  desktopWatchGeneration += 1;
  stopDesktopWatch?.();
  stopDesktopWatch = null;
}

async function watchDesktopVault(location: string) {
  if (backend?.kind !== "desktop" || backend.location !== location) return;
  const generation = ++desktopWatchGeneration;
  stopDesktopWatch?.();
  stopDesktopWatch = null;
  try {
    const unwatch = await watch(
      location,
      (event) => {
        if (
          generation === desktopWatchGeneration &&
          backend?.kind === "desktop" &&
          backend.location === location &&
          desktopWatchEventIsRelevant(event)
        ) {
          requestDesktopFileSync();
        }
      },
      { recursive: true, delayMs: DESKTOP_WATCH_DEBOUNCE_MS },
    );
    if (
      generation !== desktopWatchGeneration ||
      backend?.kind !== "desktop" ||
      backend.location !== location
    ) {
      unwatch();
      return;
    }
    stopDesktopWatch = unwatch;
  } catch (error) {
    console.warn(
      "Zerus: native vault watcher unavailable; using fallback sync",
      error,
    );
  }
}

function installDesktopFileSync() {
  if (desktopSyncTimer) return;
  desktopSyncTimer = setInterval(
    requestDesktopFileSync,
    DESKTOP_SYNC_FALLBACK_MS,
  );
}

interface DesktopSyncBasisEntry {
  id: string;
  path: string;
  externalPath: string | undefined;
  content: string;
  diskSnapshot: string | undefined;
}

function externallyChangedNoteState(
  note: Note,
  previousContent: string,
  nextContent: string,
): Pick<Note, "pinned" | "archived"> {
  const previous = readZerusMetadata(previousContent);
  // Missing metadata keeps older private state for body-only edits. Removing a
  // previously true shared flag clears it; an explicit false always wins.
  const next = readZerusMetadata(nextContent, {
    pinned: previous.pinned ? false : note.pinned,
    archived: previous.archived ? false : note.archived,
  });
  return { pinned: next.pinned, archived: next.archived };
}

function captureDesktopSyncBasis(): DesktopSyncBasisEntry[] {
  return state.notes.map((note) => ({
    id: note.id,
    path: note.path,
    externalPath: note.externalPath,
    content: note.content,
    diskSnapshot: diskSnapshots.get(note.id),
  }));
}

function desktopSyncBasisIsCurrent(basis: DesktopSyncBasisEntry[]): boolean {
  return (
    basis.length === state.notes.length &&
    basis.every((entry, index) => {
      const note = state.notes[index];
      return (
        note?.id === entry.id &&
        note.path === entry.path &&
        note.externalPath === entry.externalPath &&
        note.content === entry.content &&
        diskSnapshots.get(note.id) === entry.diskSnapshot
      );
    })
  );
}

export async function synchronizeDesktopFiles() {
  if (
    state.busyNoteIds.size > 0 ||
    desktopSyncInFlight ||
    state.status !== "ready" ||
    backend?.kind !== "desktop"
  ) {
    return;
  }
  desktopSyncRequested = false;
  desktopSyncInFlight = true;
  const activeBackend = backend;
  const syncBasis = captureDesktopSyncBasis();
  const revisionBasis = state.notes;
  try {
    const externalNotes = state.notes.filter(isExternalNote);
    const [files, dirs, externalFiles, fileLocations] = await Promise.all([
      activeBackend.loadAll(),
      activeBackend.listDirs(),
      Promise.all(
        externalNotes.map(async (note) => {
          try {
            const [content, info] = await Promise.all([
              readTextFile(note.externalPath as string),
              stat(note.externalPath as string),
            ]);
            return {
              id: note.id,
              content,
              updatedAt: (info.mtime ?? new Date()).toISOString(),
            };
          } catch {
            return { id: note.id, content: null, updatedAt: null };
          }
        }),
      ),
      loadFileLocations(activeBackend),
    ]);
    if (backend !== activeBackend || state.status !== "ready") return;
    // The filesystem scan is asynchronous. If Zerus edited, saved, renamed,
    // added, or removed a note while it was in progress, its results may describe
    // the disk from before Zerus's own write. Ignore that stale scan and let
    // the next poll compare against the new snapshot.
    if (!desktopSyncBasisIsCurrent(syncBasis) || state.busyNoteIds.size) return;

    const latestNotes = [...state.notes];
    const nextConflicts = { ...state.conflicts };
    const filesByPath = new Map(
      files.map((file) => [relativePathKey(file.path), file] as const),
    );
    const matchedFilePaths = new Set<string>();
    let notesChanged = false;
    let registryChanged = false;

    const conflictFor = (
      note: Note,
      diskContent: string | null,
      kind: NoteConflict["kind"],
    ) => {
      cancelPendingFlush(note.id);
      nextConflicts[note.id] = {
        noteId: note.id,
        currentContent: note.content,
        diskContent,
        diskPath: noteDiskPath(note),
        kind,
      };
    };

    // Preserve a note's session identity across straightforward external renames.
    const unmatchedFiles = new Set(files.map((file) => relativePathKey(file.path)));
    for (let index = 0; index < latestNotes.length; index += 1) {
      const note = latestNotes[index];
      if (isExternalNote(note) || isManagedSavedLink(note)) continue;
      const key = relativePathKey(note.path);
      if (filesByPath.has(key)) {
        unmatchedFiles.delete(key);
        continue;
      }
      if (pendingFlush.has(note.id) || inFlightFlush.has(note.id)) continue;
      const snapshot = diskSnapshots.get(note.id);
      if (snapshot === undefined || note.content !== snapshot) continue;
      const candidates = [...unmatchedFiles]
        .map((candidateKey) => filesByPath.get(candidateKey))
        .filter((file) => file && (readZerusMetadata(file.content).id === note.id || file.content === snapshot));
      if (candidates.length !== 1) continue;
      const renamedFile = candidates[0] as (typeof files)[number];
      const renamedKey = relativePathKey(renamedFile.path);
      unmatchedFiles.delete(renamedKey);
      matchedFilePaths.add(renamedKey);
      latestNotes[index] = {
        ...note,
        path: renamedFile.path,
        content: renamedFile.content,
        ...externallyChangedNoteState(note, snapshot, renamedFile.content),
        updatedAt: renamedFile.updatedAt,
      };
      diskSnapshots.set(note.id, renamedFile.content);
      delete nextConflicts[note.id];
      notesChanged = true;
    }

    for (let index = latestNotes.length - 1; index >= 0; index -= 1) {
      const note = latestNotes[index];
      if (isExternalNote(note) || isManagedSavedLink(note)) continue;
      const key = relativePathKey(note.path);
      const file = filesByPath.get(key);
      if (file) {
        matchedFilePaths.add(key);
        const snapshot = diskSnapshots.get(note.id);
        if (file.content === snapshot) continue;
        if (pendingFlush.has(note.id) || inFlightFlush.has(note.id)) continue;
        if (nextConflicts[note.id] || note.content !== snapshot) {
          conflictFor(note, file.content, "modified");
          continue;
        }
        const historyContent = readZerusMetadata(file.content).id
          ? file.content
          : setZerusState(file.content, { id: note.id });
        if (historyContent !== file.content) {
          await activeBackend.write(note.path, historyContent);
        }
        await recordHistorySafely(
          note.id,
          snapshot ?? note.content,
          historyContent,
          "external",
        );
        latestNotes[index] = {
          ...note,
          content: historyContent,
          ...externallyChangedNoteState(
            note,
            snapshot ?? note.content,
            historyContent,
          ),
          updatedAt: file.updatedAt,
        };
        diskSnapshots.set(note.id, historyContent);
        notesChanged = true;
        continue;
      }

      if (pendingFlush.has(note.id) || inFlightFlush.has(note.id)) continue;
      const snapshot = diskSnapshots.get(note.id);
      if (nextConflicts[note.id] || note.content !== snapshot) {
        conflictFor(note, null, "deleted");
        continue;
      }
      latestNotes.splice(index, 1);
      diskSnapshots.delete(note.id);
      delete nextConflicts[note.id];
      notesChanged = true;
    }

    for (const file of files) {
      const key = relativePathKey(file.path);
      if (matchedFilePaths.has(key)) continue;
      const note = noteFromVaultFile(file, new Set(), new Set());
      latestNotes.push(note);
      diskSnapshots.set(note.id, note.content);
      notesChanged = true;
    }

    for (const externalFile of externalFiles) {
      const index = latestNotes.findIndex(
        (note) => note.id === externalFile.id && isExternalNote(note),
      );
      if (index < 0) continue;
      const note = latestNotes[index];
      if (pendingFlush.has(note.id) || inFlightFlush.has(note.id)) continue;
      const snapshot = diskSnapshots.get(note.id);
      if (externalFile.content === null) {
        if (nextConflicts[note.id] || note.content !== snapshot) {
          conflictFor(note, null, "deleted");
        } else {
          latestNotes.splice(index, 1);
          diskSnapshots.delete(note.id);
          delete nextConflicts[note.id];
          forgetExternalPath(note.externalPath as string);
          registryChanged = true;
          notesChanged = true;
        }
        continue;
      }
      if (externalFile.content === snapshot) continue;
      if (nextConflicts[note.id] || note.content !== snapshot) {
        conflictFor(note, externalFile.content, "modified");
      } else {
        latestNotes[index] = {
          ...note,
          content: externalFile.content,
          updatedAt: externalFile.updatedAt ?? new Date().toISOString(),
        };
        diskSnapshots.set(note.id, externalFile.content);
        notesChanged = true;
      }
    }

    const extraTypes = dirs
      .filter(isNoteTypeDirectory)
      .map((dir) => dir.split("/").slice(0, MAX_TYPE_DEPTH));
    const typesChanged =
      JSON.stringify(extraTypes) !== JSON.stringify(state.extraTypes);
    const conflictsChanged =
      JSON.stringify(nextConflicts) !== JSON.stringify(state.conflicts);
    const locationsChanged =
      JSON.stringify(fileLocations) !== JSON.stringify(state.fileLocations);
    const uniqueNotes = [
      ...new Map(
        latestNotes.map((note) => [
          isExternalNote(note)
            ? `external:${note.externalPath}`
            : `path:${note.path}`,
          note,
        ]),
      ).values(),
    ];
    if (uniqueNotes.length !== latestNotes.length) notesChanged = true;
    if (notesChanged || typesChanged || conflictsChanged || locationsChanged) {
      setState({
        notes: uniqueNotes,
        extraTypes: typesChanged ? extraTypes : state.extraTypes,
        conflicts: nextConflicts,
        fileLocations: locationsChanged ? fileLocations : state.fileLocations,
      });
      if (notesChanged) {
        stabilizeVaultLinks();
        migrateLegacyRelations();
        saveNoteDisplayState();
      }
      if (notesChanged || locationsChanged) promoteLocalFileHubs();
    }
    if (registryChanged) saveExternalPaths();
    if (notesChanged || typesChanged || locationsChanged) {
      saveCurrentStartupCache();
    }
    await refreshPropertiesPaneLayout(activeBackend);
    await refreshSyncedRevisions(revisionBasis, activeBackend);
  } catch (error) {
    console.error("Zerus: failed to synchronize files", error);
  } finally {
    desktopSyncInFlight = false;
    if (desktopSyncRequested) {
      desktopSyncRequested = false;
      void synchronizeDesktopFiles();
    }
  }
}

// ---- path helpers ----------------------------------------------------------

function takenPaths(exceptId?: string): Set<string> {
  const paths = new Set(
    state.notes
      .filter((note) => note.id !== exceptId && !isExternalNote(note))
      .map((note) => note.path.toLowerCase()),
  );
  if (state.isNotePaginationEnabled) {
    mobileNoteEntries.forEach((entry) => paths.add(entry.path.toLowerCase()));
  }
  return paths;
}

function uniquePath(dir: string, stem: string, exceptId?: string): string {
  const taken = takenPaths(exceptId);
  const prefix = dir ? `${dir}/` : "";
  for (let n = 0; ; n++) {
    const candidate = `${prefix}${stem}${n === 0 ? "" : ` ${n + 1}`}.md`;
    if (!taken.has(candidate.toLowerCase())) return candidate;
  }
}

async function writeUniquePathOnDisk(
  dir: string,
  stem: string,
  content: string,
  exceptId?: string,
  currentPath?: string,
): Promise<string> {
  if (!backend) throw new Error("Vault is unavailable");
  const taken = takenPaths(exceptId);
  const prefix = dir ? `${dir}/` : "";
  for (let n = 0; ; n++) {
    const candidate = `${prefix}${stem}${n === 0 ? "" : ` ${n + 1}`}.md`;
    if (taken.has(candidate.toLowerCase())) continue;
    if (candidate === currentPath) return candidate;
    try {
      await backend.writeNew(candidate, content);
      return candidate;
    } catch (error) {
      // Another process may have claimed the candidate after our last reload.
      if (await backend.exists(candidate)) continue;
      throw error;
    }
  }
}

function isSafeTypePath(typePath: string[]): boolean {
  return (
    typePath.length > 0 &&
    typePath.length <= MAX_TYPE_DEPTH &&
    typePath.every(
      (segment) =>
        segment.length > 0 &&
        segment !== "." &&
        segment !== ".." &&
        !/[\\/\0]/.test(segment),
    )
  );
}

function updateNote(id: string, patch: Partial<Note>, editing = false) {
  const previous = state.notes.find((note) => note.id === id);
  const notes = state.notes.map((note) =>
    note.id === id ? { ...note, ...patch } : note,
  );
  if (previous && patch.path && patch.path !== previous.path) {
    updateMobileEntry(previous.path, patch.path, patch.updatedAt ?? previous.updatedAt);
  }
  const summary = editing ? {} : state.isNotePaginationEnabled
    ? summarizeMobileEntries(mobileNoteEntries)
    : {
        totalNoteCount: notes.filter(
          (note) => !isExternalNote(note) && !isTrashed(note),
        ).length,
      };
  setState({
    notes,
    ...summary,
  }, editing);
}

function setNoteBusy(id: string, busy: boolean) {
  const busyNoteIds = new Set(state.busyNoteIds);
  if (busy) busyNoteIds.add(id);
  else busyNoteIds.delete(id);
  setState({ busyNoteIds });
}

function reportError(action: string, error: unknown) {
  console.error(`Zerus: failed to ${action}`, error);
  showError(`Failed to ${action}: ${error}`);
}

// ---- content editing with debounced file sync ------------------------------

function noteDiskPath(note: Note): string {
  return noteAbsolutePath(note, state.location) ?? note.path;
}

function cancelPendingFlush(id: string) {
  const timer = pendingFlush.get(id);
  if (timer) clearTimeout(timer);
  pendingFlush.delete(id);
}

function setNoteConflict(
  note: Note,
  diskContent: string | null,
  kind: NoteConflict["kind"],
) {
  cancelPendingFlush(note.id);
  setState({
    conflicts: {
      ...state.conflicts,
      [note.id]: {
        noteId: note.id,
        currentContent: note.content,
        diskContent,
        diskPath: noteDiskPath(note),
        kind,
      },
    },
  });
}

function clearNoteConflict(id: string) {
  if (!state.conflicts[id]) return;
  const conflicts = { ...state.conflicts };
  delete conflicts[id];
  setState({ conflicts });
}

async function readNoteFromDisk(note: Note): Promise<string | null> {
  try {
    if (note.externalPath) return await readTextFile(note.externalPath);
    if (!backend || !(await backend.exists(note.path))) return null;
    return await backend.readText(note.path);
  } catch (error) {
    // A failed cloud download is not evidence that the note was deleted.
    if (backend instanceof GoogleDriveVault) throw error;
    return null;
  }
}

async function diskStillMatchesSnapshot(note: Note): Promise<boolean> {
  const snapshot = diskSnapshots.get(note.id);
  if (snapshot === undefined) return true;
  const diskContent = await readNoteFromDisk(note);
  if (diskContent === snapshot) return true;
  setNoteConflict(note, diskContent, diskContent === null ? "deleted" : "modified");
  return false;
}

/** Persist identities and bind legacy references using the pre-rename catalogue. */
function stabilizeVaultLinks(catalogue = state.notes) {
  const resolve = createNoteResolver(catalogue);
  for (const note of state.notes) {
    if (isExternalNote(note) || isManagedSavedLink(note) || isTrashed(note) ||
        state.loadingNoteIds.has(note.id) || state.conflicts[note.id]) continue;
    const content = state.hasMoreNotes ? note.content : stabilizeNoteLinks(note, catalogue, state.schemas, resolve);
    const identified = readZerusMetadata(content).id ? content : setZerusState(content, { id: note.id });
    if (identified !== note.content) queueNoteContent(note.id, identified);
  }
}

export function updateNoteContent(id: string, content: string, editing = false) {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || closingAfterFlush || state.busyNoteIds.has(id) || state.loadingNoteIds.has(id)) return;
  if (!isExternalNote(note) && !isManagedSavedLink(note)) {
    if (noteTitle(note) !== noteTitle({ ...note, content })) stabilizeVaultLinks();
    if (!state.hasMoreNotes) content = stabilizeNoteLinks({ ...note, content }, state.notes, state.schemas);
    content = setZerusState(content, { id: note.id });
  }
  queueNoteContent(id, content, editing);
}

function queueNoteContent(id: string, content: string, editing = false) {
  if (
    closingAfterFlush ||
    state.busyNoteIds.has(id) ||
    state.loadingNoteIds.has(id)
  ) {
    return;
  }
  if (backend instanceof GoogleDriveVault) {
    const note = state.notes.find((candidate) => candidate.id === id);
    if (note && !note.externalPath) {
      try { backend.stageDraft(note.path, content, diskSnapshots.get(id)); }
      catch (error) { reportError("keep a local copy of your Drive edit", error); return; }
    }
  }
  updateNote(id, { content, updatedAt: new Date().toISOString() }, editing);
  if (state.isRefreshing) {
    startupEditedNoteIds.add(id);
    return;
  }
  const conflict = state.conflicts[id];
  if (conflict) {
    setState({
      conflicts: {
        ...state.conflicts,
        [id]: { ...conflict, currentContent: content },
      },
    });
    return;
  }
  const existing = pendingFlush.get(id);
  if (existing) clearTimeout(existing);
  pendingFlush.set(
    id,
    setTimeout(() => void flushNote(id), FLUSH_DELAY_MS),
  );
}

/** Writes the freshest content to disk after any earlier write for this note. */
async function persistNote(
  id: string,
  force = false,
  recreateMissing = false,
): Promise<boolean> {
  let note = state.notes.find((candidate) => candidate.id === id);
  if (!note) return true;
  try {
    const priorContent = diskSnapshots.get(id);
    if (state.hasMoreNotes && priorContent !== undefined &&
        noteTitle({ ...note, content: priorContent }) !== noteTitle(note)) {
      if (!(await loadAllNotes())) return false;
      note = state.notes.find((candidate) => candidate.id === id);
      if (!note) return true;
      stabilizeVaultLinks(state.notes.map((candidate) => candidate.id === id
        ? { ...note!, content: priorContent } : candidate));
      note = state.notes.find((candidate) => candidate.id === id)!;
    }
    if (!force) {
      if (state.conflicts[id]) return false;
      if (!(await diskStillMatchesSnapshot(note))) return false;
    }
    if (note.externalPath) {
      // Unchanged external files need no write; this keeps read-only sources
      // (mounted disk images, locked files) usable for viewing.
      if (diskSnapshots.get(id) === note.content) return true;
      await writeTextFile(note.externalPath, note.content);
      diskSnapshots.set(id, note.content);
      return true;
    }
    if (!backend) return false;
    const previousContent = diskSnapshots.get(id) ?? note.content;
    if (!readZerusMetadata(note.content).id) {
      const content = setZerusState(note.content, { id: note.id });
      note = { ...note, content };
      updateNote(id, { content });
    }
    const historySource = pendingHistorySource.get(id) ?? localHistorySource();
    if (isManagedSavedLink(note)) {
      await backend.write(note.path, note.content);
      if (backend instanceof GoogleDriveVault) backend.clearDraft(note.path, note.content);
      diskSnapshots.set(id, note.content);
      pendingHistorySource.delete(id);
      await recordHistorySafely(id, previousContent, note.content, historySource);
      saveCurrentStartupCache();
      return true;
    }
    let path = note.path;
    const desiredStem = sanitizeFileStem(noteTitle(note));
    if (
      !recreateMissing &&
      desiredStem !== fileStem(note.path) &&
      !isTrashed(note)
    ) {
      const dir = note.path.split("/").slice(0, -1).join("/");
      const target = await writeUniquePathOnDisk(
        dir,
        desiredStem,
        note.content,
        id,
        note.path,
      );
      if (target !== note.path) {
        try {
          await backend.removeFile(note.path);
        } catch (error) {
          await backend.removeFile(target).catch(() => {});
          throw error;
        }
        path = target;
        updateNote(id, { path });
        saveNoteDisplayState();
      }
    }
    await backend.write(path, note.content);
    if (backend instanceof GoogleDriveVault) backend.clearDraft(note.path, note.content);
    diskSnapshots.set(id, note.content);
    pendingHistorySource.delete(id);
    await recordHistorySafely(id, previousContent, note.content, historySource);
    saveCurrentStartupCache();
    return true;
  } catch (error) {
    // Retain failed cloud saves for the next flush; switching/reloading must not discard them.
    if (backend instanceof GoogleDriveVault) startupEditedNoteIds.add(id);
    reportError("save note", error);
    return false;
  }
}

async function flushNote(id: string): Promise<boolean> {
  pendingFlush.delete(id);
  const previous = inFlightFlush.get(id) ?? Promise.resolve(true);
  const operation = previous.then(() => persistNote(id));
  inFlightFlush.set(id, operation);
  const saved = await operation;
  if (inFlightFlush.get(id) === operation) inFlightFlush.delete(id);
  return saved;
}

async function flushUntilIdle(id: string): Promise<boolean> {
  do {
    const timer = pendingFlush.get(id);
    if (timer) clearTimeout(timer);
    if (!(await flushNote(id))) return false;
  } while (pendingFlush.has(id) || inFlightFlush.has(id));
  return true;
}

/** Immediately persists all pending debounced note edits. */
export async function flushPendingWrites(): Promise<boolean> {
  return flushAll();
}

/** Immediately persists pending edits for one note. Used by cancellable bulk work. */
export async function flushNoteWrites(id: string): Promise<boolean> {
  if (state.conflicts[id]) return false;
  return flushUntilIdle(id);
}

async function flushAll(
  options: { allowConflicts?: boolean } = {},
): Promise<boolean> {
  if (pendingRevisionChanges.size) await Promise.allSettled([...pendingRevisionChanges]);
  const conflictIds = new Set(Object.keys(state.conflicts));
  const suspendedConflictCount = [...suspendedDesktopConflicts.values()].reduce(
    (total, conflicts) => total + conflicts.length,
    0,
  );
  if (
    !options.allowConflicts &&
    (conflictIds.size > 0 || suspendedConflictCount > 0)
  ) {
    showError(
      suspendedConflictCount > 0
        ? "Switch back to vaults marked Needs review and resolve their note changes before closing Zerus."
        : "Resolve note changes from disk before closing Zerus.",
    );
    return false;
  }
  let saved = true;
  for (const id of [...startupEditedNoteIds]) {
    if (conflictIds.has(id)) continue;
    // The active startup scan still needs this marker to preserve the edit,
    // even if it has already reached disk. loadVault clears it after merging.
    if (await flushUntilIdle(id)) {
      if (!state.isRefreshing) startupEditedNoteIds.delete(id);
    } else saved = false;
  }
  do {
    const ids = new Set(
      [...pendingFlush.keys(), ...inFlightFlush.keys()].filter(
        (id) => !conflictIds.has(id),
      ),
    );
    for (const id of ids) {
      if (!(await flushUntilIdle(id))) saved = false;
    }
  } while (
    [...pendingFlush.keys(), ...inFlightFlush.keys()].some(
      (id) => !conflictIds.has(id),
    )
  );
  await typeViewsWriteInFlight;
  await savedTypeViewsWriteInFlight;
  return saved;
}

export async function resolveNoteConflict(
  id: string,
  resolution: "disk" | "current",
): Promise<boolean> {
  const conflict = state.conflicts[id];
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!conflict || !note) return false;

  if (resolution === "disk") {
    if (conflict.diskContent === null) {
      if (backend instanceof GoogleDriveVault) backend.clearDraft(note.path);
      diskSnapshots.delete(id);
      clearNoteConflict(id);
      if (note.externalPath) {
        forgetExternalPath(note.externalPath);
        saveExternalPaths();
      }
      setState({ notes: state.notes.filter((candidate) => candidate.id !== id) });
      return true;
    }
    const previousContent = note.content;
    const diskContent = note.externalPath || readZerusMetadata(conflict.diskContent).id
      ? conflict.diskContent
      : setZerusState(conflict.diskContent, { id: note.id });
    if (!note.externalPath && backend && diskContent !== conflict.diskContent) {
      await backend.write(note.path, diskContent);
    }
    diskSnapshots.set(id, diskContent);
    updateNote(id, {
      content: diskContent,
      updatedAt: new Date().toISOString(),
    });
    clearNoteConflict(id);
    if (backend instanceof GoogleDriveVault) backend.clearDraft(note.path);
    await recordHistorySafely(id, previousContent, diskContent, "external");
    return true;
  }

  clearNoteConflict(id);
  const saved = await persistNote(id, true, conflict.kind === "deleted");
  if (!saved) {
    setNoteConflict(note, conflict.diskContent, conflict.kind);
    return false;
  }
  return true;
}

export function getNoteConflict(id: string): NoteConflict | null {
  return state.conflicts[id] ?? null;
}

export async function getNoteHistoryVersions(
  id: string,
): Promise<NoteHistoryVersion[]> {
  if (!backend) return [];
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || isExternalNote(note)) return [];
  return listNoteHistory(backend, id);
}

export async function getNoteRevisions(id: string): Promise<NoteRevisions | null> {
  const targetBackend = backend;
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!targetBackend || !note || isExternalNote(note)) return null;
  return readNoteRevisions(targetBackend, note);
}

export function updateNoteRevision(id: string, action: RevisionAction): Promise<void> {
  const operation = performNoteRevisionChange(id, action);
  pendingRevisionChanges.add(operation);
  void operation.finally(() => pendingRevisionChanges.delete(operation)).catch(() => {});
  return operation;
}

async function performNoteRevisionChange(id: string, action: RevisionAction): Promise<void> {
  const targetBackend = backend;
  if (!targetBackend || state.busyNoteIds.has(id) || state.loadingNoteIds.has(id) || state.isRefreshing) {
    throw new Error("Wait for this note to finish loading or saving.");
  }
  setNoteBusy(id, true);
  try {
    if (!(await flushUntilIdle(id))) throw new Error("Save this note and resolve any conflicts first.");
    const note = state.notes.find((candidate) => candidate.id === id);
    if (!note || backend !== targetBackend) throw new Error("The vault changed. Please try again.");
    const result = await changeNoteRevision(targetBackend, note, action);
    if (backend !== targetBackend) return;
    diskSnapshots.set(id, result.content);
    updateNote(id, { content: result.content, updatedAt: new Date().toISOString() });
    if (targetBackend instanceof GoogleDriveVault) targetBackend.clearDraft(note.path);
    await recordHistorySafely(id, note.content, result.content, localHistorySource());
    setState({
      trashedRevisions: await listTrashedRevisions(targetBackend),
      revisionVersion: state.revisionVersion + 1,
    });
    saveCurrentStartupCache();
  } catch (error) {
    // A failed acknowledgement can follow a successful note write. Reconcile it
    // before another autosave could overwrite the committed revision pointer.
    const latest = state.notes.find((candidate) => candidate.id === id);
    if (latest && backend === targetBackend) {
      try {
        const disk = await targetBackend.readText(latest.path);
        if (disk !== latest.content) setNoteConflict(latest, disk, "modified");
      } catch { /* Keep the existing draft and report the original write failure. */ }
    }
    throw error;
  } finally {
    setNoteBusy(id, false);
  }
}

/** Revision previews read vault copies; never open a frozen asset in an editable native app. */
export async function readRevisionFile(path: string): Promise<Uint8Array> {
  if (!backend) throw new Error("The vault is unavailable.");
  if (!path.startsWith(".zerus/revisions/notes/") || path.split("/").includes("..")) {
    throw new Error("Invalid revision file.");
  }
  return backend.readBinary(path);
}

export async function exportRevisionFile(path: string, name: string): Promise<void> {
  const bytes = await readRevisionFile(path);
  await exportFileBytes(bytes, name);
}

async function exportFileBytes(bytes: Uint8Array, name: string): Promise<void> {
  if (isIOSRuntime()) {
    await openMobileFileData(name, bytes);
    return;
  }
  if (isTauri()) {
    const { save } = await import("@tauri-apps/plugin-dialog");
    const destination = await save({ defaultPath: name });
    if (destination) {
      const { writeFile } = await import("@tauri-apps/plugin-fs");
      await writeFile(destination, bytes);
    }
    return;
  }
  const url = URL.createObjectURL(new Blob([bytes as BlobPart]));
  const link = document.createElement("a");
  link.href = url;
  link.download = name;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 30_000);
}

export async function setNoteHistoryVersion(
  noteId: string,
  versionId: string,
  patch: { kept?: boolean; label?: string | null },
): Promise<void> {
  if (!backend) return;
  await updateHistoryVersion(backend, noteId, versionId, patch);
}

export async function restoreNoteHistoryVersion(
  noteId: string,
  versionId: string,
): Promise<boolean> {
  if (!backend) return false;
  const note = state.notes.find((candidate) => candidate.id === noteId);
  if (!note || isExternalNote(note)) return false;
  if (!(await flushUntilIdle(noteId))) return false;
  const version = (await listNoteHistory(backend, noteId)).find(
    (candidate) => candidate.id === versionId,
  );
  if (!version || version.incomplete) return false;
  try {
    const withImages = await materializeHistoryImages(backend, version);
    const content = preserveCurrentZerusMetadata(withImages, note.content);
    if (content === note.content) return true;
    pendingHistorySource.set(noteId, "restore");
    updateNoteContent(noteId, content);
    return flushUntilIdle(noteId);
  } catch (error) {
    reportError("restore note version", error);
    return false;
  }
}

export async function clearNoteVersionHistory(noteId: string): Promise<void> {
  if (!backend) return;
  await clearStoredNoteHistory(backend, noteId);
}

/** Applies one vault-wide layout change; a failed save restores the last saved layout. */
export async function updatePropertiesPaneLayout(layout: PropertiesPaneLayout): Promise<void> {
  if (!backend || state.status !== "ready" || state.propertiesPaneLayoutSaving) return;
  const target = backend;
  const generation = vaultLoadGeneration;
  const previous = state.propertiesPaneLayout;
  const next = normalizePropertiesPaneLayout(layout);
  setState({ propertiesPaneLayout: next, propertiesPaneLayoutSaving: true, propertiesPaneLayoutError: null });
  try {
    await target.write(PROPERTIES_PANE_PATH, JSON.stringify(next, null, 2));
    if (backend === target && generation === vaultLoadGeneration) setState({ propertiesPaneLayoutSaving: false });
  } catch (error) {
    if (backend === target && generation === vaultLoadGeneration) setState({
      propertiesPaneLayout: previous, propertiesPaneLayoutSaving: false,
      propertiesPaneLayoutError: `Could not save the properties pane layout. ${String(error)}`,
    });
  }
}

async function refreshPropertiesPaneLayout(target: VaultBackend): Promise<void> {
  if (state.propertiesPaneLayoutSaving) return;
  const previous = state.propertiesPaneLayout;
  const generation = vaultLoadGeneration;
  const next = await loadPropertiesPaneLayout(target);
  if (backend === target && generation === vaultLoadGeneration && !state.propertiesPaneLayoutSaving &&
      state.propertiesPaneLayout === previous && JSON.stringify(previous) !== JSON.stringify(next)) {
    setState({ propertiesPaneLayout: next });
  }
}

export async function updateVersionHistorySettings(
  settings: HistorySettings,
): Promise<void> {
  if (!backend) return;
  const historySettings = await saveHistorySettings(backend, settings);
  setState({ historySettings });
}

export async function clearVaultVersionHistory(): Promise<void> {
  if (!backend) return;
  await clearAllStoredHistory(backend);
}

function installDesktopCloseHook() {
  if (desktopCloseHookInstalled) return;
  desktopCloseHookInstalled = true;
  const appWindow = getCurrentWindow();
  void appWindow
    .onCloseRequested(async (event) => {
      if (closingAfterFlush) return;
      event.preventDefault();
      closingAfterFlush = true;
      if (!(await flushAll())) {
        closingAfterFlush = false;
        return;
      }
      // `close()` emits another close-request event. Re-entering that event from
      // inside this handler can leave the native close request waiting forever
      // on macOS. The request has already been approved after the flush, so
      // force the window to close without emitting the event again.
      await appWindow.destroy();
      closingAfterFlush = false;
    })
    .catch((error) => reportError("install safe close handler", error));
}

async function collectPendingDesktopOpenPaths() {
  const paths = await invoke<string[]>("take_pending_open_files");
  if (!paths.length) return;
  pendingDesktopOpenPaths.push(...paths);
  await drainDesktopOpenPaths();
}

function installDesktopOpenHook() {
  if (desktopOpenHookInstalled) return;
  desktopOpenHookInstalled = true;
  void listen("zerus-open-files", () => {
    void collectPendingDesktopOpenPaths().catch((error) =>
      reportError("open file from desktop", error),
    );
  })
    .then(() => collectPendingDesktopOpenPaths())
    .catch((error) => reportError("install desktop file-open handler", error));
}

async function drainDesktopOpenPaths(): Promise<void> {
  if (state.status !== "ready" || pendingDesktopOpenPaths.length === 0) return;
  if (desktopOpenDrain) return desktopOpenDrain;

  desktopOpenDrain = (async () => {
    while (state.status === "ready" && pendingDesktopOpenPaths.length > 0) {
      const paths = pendingDesktopOpenPaths.splice(0);
      // Markdown files are editable external notes. Every other file is kept
      // opaque and represented by a safe linked-file note.
      const notePaths = paths.filter(isMarkdownFilePath);
      const documentPaths = paths.filter((path) => !isMarkdownFilePath(path));
      const ids = [
        ...(await openDocumentPathsFromDesktop(documentPaths)),
        ...(await openExternalPaths(notePaths)),
      ];
      if (!ids.length) continue;
      const firstNote = state.notes.find((note) => note.id === ids[0]);
      const firstNoteIsExternal = firstNote
        ? isExternalNote(firstNote)
        : false;
      desktopOpenListeners.forEach((listener) =>
        listener(ids, firstNoteIsExternal, !!firstNote && !!getFileHubReference(firstNote)),
      );
    }
  })().finally(() => {
    desktopOpenDrain = null;
  });
  return desktopOpenDrain;
}

export async function openDocumentPathsFromDesktop(
  paths: string[],
): Promise<string[]> {
  const ids: string[] = [];
  for (const path of paths) {
    const note = await createFileHubNote(state.defaultNoteType, path);
    if (note) ids.push(note.id);
  }
  return ids;
}

export function onDesktopNotesOpened(
  listener: (
    ids: string[],
    firstNoteIsExternal: boolean,
    firstNoteIsFileHub: boolean,
  ) => void,
): () => void {
  desktopOpenListeners.add(listener);
  return () => desktopOpenListeners.delete(listener);
}

if (typeof window !== "undefined" && !isTauri()) {
  window.addEventListener("beforeunload", () => {
    void flushAll();
  });
}

// ---- external note operations ---------------------------------------------

/** Opens one or more markdown files without assigning them a vault type. */
export async function openExternalNotes(): Promise<string[]> {
  if (!isTauri()) return [];
  if (isIOSRuntime()) {
    const paths = (await pickMobileExternalNotes()).map((file) => file.path);
    return openExternalPaths(paths);
  }
  let picked: string | string[] | null;
  try {
    picked = await openDialog({
      multiple: true,
      title: "Open external markdown notes",
      filters: [{ name: "Markdown", extensions: ["md", "markdown"] }],
    });
  } catch (error) {
    reportError("open external notes", error);
    return [];
  }
  if (!picked) return [];
  const desktopPaths = typeof picked === "string" ? [picked] : picked;
  return openExternalPaths(desktopPaths);
}

async function openExternalPaths(paths: string[]): Promise<string[]> {
  const openedIds: string[] = [];
  const newNotes: Note[] = [];

  const distinctPaths = new Map<string, string>();
  for (const path of await Promise.all(paths.map(canonicalizeFsPath))) {
    distinctPaths.set(normalizeFsPath(path), path);
  }
  const vaultNotesByPath = new Map(
    await Promise.all(
      state.notes
        .filter((note) => !isExternalNote(note))
        .map(async (note) => [
          normalizeFsPath(
            await canonicalizeFsPath(
              noteAbsolutePath(note, state.location) ?? "",
            ),
          ),
          note.id,
        ] as const),
    ),
  );
  for (const [normalizedPath, path] of distinctPaths) {
    const existingExternal = state.notes.find(
      (note) =>
        !!note.externalPath &&
        normalizeFsPath(note.externalPath) === normalizedPath,
    );
    if (existingExternal) {
      registerExternalPath(path);
      openedIds.push(existingExternal.id);
      continue;
    }
    const existingVaultId = vaultNotesByPath.get(normalizedPath);
    if (existingVaultId) {
      openedIds.push(existingVaultId);
      continue;
    }
    try {
      const note = await readExternalNote(path);
      registerExternalPath(path);
      newNotes.push(note);
      openedIds.push(note.id);
    } catch (error) {
      reportError(`open ${externalFileName(path)}`, error);
    }
  }

  if (newNotes.length) {
    for (const note of newNotes) diskSnapshots.set(note.id, note.content);
    setState({ notes: [...newNotes, ...state.notes] });
  }
  if (openedIds.length) saveExternalPaths();
  return openedIds;
}

/**
 * Stops tracking an external note without deleting the source file. Pending
 * edits are saved first; if that save fails (for example on a read-only
 * volume), the note stays open and `unsavedExternalCloseId` asks the user
 * whether to close without saving. `discardUnsaved` drops pending edits.
 */
export async function closeExternalNote(
  id: string,
  options: { discardUnsaved?: boolean } = {},
): Promise<void> {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || !isExternalNote(note) || state.busyNoteIds.has(id)) return;
  setNoteBusy(id, true);
  try {
    if (options.discardUnsaved) {
      const timer = pendingFlush.get(id);
      if (timer) clearTimeout(timer);
      pendingFlush.delete(id);
      await inFlightFlush.get(id)?.catch(() => false);
      inFlightFlush.delete(id);
      startupEditedNoteIds.delete(id);
    } else if (!(await flushUntilIdle(id))) {
      setState({ unsavedExternalCloseId: id });
      return;
    }
    if (state.unsavedExternalCloseId === id) {
      setState({ unsavedExternalCloseId: null });
    }
    const current = state.notes.find((candidate) => candidate.id === id);
    if (!current?.externalPath) return;
    setState({ notes: state.notes.filter((candidate) => candidate.id !== id) });
    diskSnapshots.delete(id);
    clearNoteConflict(id);
    forgetExternalPath(current.externalPath);
    saveExternalPaths();
  } finally {
    setNoteBusy(id, false);
  }
}

/** External note awaiting a close-without-saving choice, if any. */
export function getUnsavedExternalCloseId(): string | null {
  return state.unsavedExternalCloseId;
}

/** Dismisses the close-without-saving prompt and keeps the note open. */
export function cancelUnsavedExternalClose(): void {
  if (state.unsavedExternalCloseId !== null) {
    setState({ unsavedExternalCloseId: null });
  }
}

/** Copies an external file into the selected vault type, preserving the source. */
export async function copyExternalNoteToVault(
  id: string,
  typePath: string[],
): Promise<Note | null> {
  if (!backend || !isSafeTypePath(typePath) || state.busyNoteIds.has(id)) {
    return null;
  }
  const initial = state.notes.find((candidate) => candidate.id === id);
  if (!initial?.externalPath) return null;
  setNoteBusy(id, true);
  try {
    if (!(await flushUntilIdle(id))) return null;
    const source = state.notes.find((candidate) => candidate.id === id);
    if (!source?.externalPath) return null;
    const existedKeys = existingTypeKeys();
    let importedImages: ImportedExternalImages | null = null;
    try {
      importedImages = await importExternalNoteImages(source);
      const copiedId = crypto.randomUUID();
      const createdAt = new Date().toISOString();
      const content = setZerusState(importedImages.content, { id: copiedId });
      const path = await writeUniquePathOnDisk(
        typeKey(typePath),
        fileStem(source.externalPath),
        content,
      );
      const copied: Note = {
        id: copiedId,
        path,
        content,
        pinned: false,
        archived: false,
        createdAt,
        updatedAt: createdAt,
      };
      diskSnapshots.set(copied.id, content);
      if (state.isNotePaginationEnabled) {
        mobileNoteEntries.push({
          path,
          createdAt: copied.createdAt,
          updatedAt: copied.updatedAt,
        });
        sortMobileEntries();
      }
      const summary = state.isNotePaginationEnabled
        ? summarizeMobileEntries(mobileNoteEntries)
        : { totalNoteCount: state.totalNoteCount + 1 };
      setState({ notes: [copied, ...state.notes], ...summary });
      suggestIconsForNewType(typePath, existedKeys);
      return copied;
    } catch (error) {
      if (importedImages) {
        await rollbackImportedExternalImages(importedImages.copiedPaths);
      }
      reportError("copy external note to vault", error);
      return null;
    }
  } finally {
    setNoteBusy(id, false);
  }
}

/** Moves an external file into the selected vault type and removes the source. */
export async function moveExternalNoteToVault(
  id: string,
  typePath: string[],
  options: { keepSourceImages?: boolean } = {},
): Promise<boolean> {
  if (!backend || !isSafeTypePath(typePath) || state.busyNoteIds.has(id)) {
    return false;
  }
  const initial = state.notes.find((candidate) => candidate.id === id);
  if (!initial?.externalPath) return false;
  setNoteBusy(id, true);
  try {
    if (!(await flushUntilIdle(id))) return false;
    const note = state.notes.find((candidate) => candidate.id === id);
    if (!note?.externalPath) return false;
    const existedKeys = existingTypeKeys();
    let target: string | null = null;
    let importedImages: ImportedExternalImages | null = null;
    try {
      importedImages = await importExternalNoteImages(note);
      target = await writeUniquePathOnDisk(
        typeKey(typePath),
        fileStem(note.externalPath),
        importedImages.content,
        id,
      );
      try {
        await removeFsFile(note.externalPath);
      } catch (error) {
        await backend.removeFile(target).catch(() => {});
        await rollbackImportedExternalImages(importedImages.copiedPaths);
        throw error;
      }
      updateNote(id, {
        path: target,
        externalPath: undefined,
        content: importedImages.content,
      });
      diskSnapshots.set(id, importedImages.content);
      forgetExternalPath(note.externalPath);
      saveExternalPaths();
      suggestIconsForNewType(typePath, existedKeys);
      for (const sourcePath of options.keepSourceImages ? [] : importedImages.sourcePaths) {
        try {
          await removeFsFile(sourcePath);
        } catch (error) {
          reportError(`remove moved image ${fileNameFromPath(sourcePath)}`, error);
        }
      }
      return true;
    } catch (error) {
      if (!target && importedImages) {
        await rollbackImportedExternalImages(importedImages.copiedPaths);
      }
      reportError("move external note to vault", error);
      return false;
    }
  } finally {
    setNoteBusy(id, false);
  }
}

export async function revealNoteInDesktop(id: string): Promise<void> {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note) return;
  const path = noteAbsolutePath(note, state.location);
  if (!path || !isTauri()) return;
  try {
    await invoke("reveal_in_file_manager", { path });
  } catch (error) {
    reportError("reveal note in desktop", error);
  }
}

// ---- file hubs --------------------------------------------------------------

export interface FileHubStatus {
  resolved: ResolvedFileHub;
  exists: boolean;
  size: number | null;
  modifiedAt: string | null;
}

export type AttachFileResult =
  | { status: "attached"; noteId: string }
  | { status: "duplicate"; noteId: string }
  | { status: "needs-choice"; path: string }
  | { status: "failed" };

function resolvedHub(note: Note): ResolvedFileHub | null {
  const reference = getFileHubReference(note);
  if (!reference) return null;
  if (reference.kind === "vault" && reference.path && backend?.absolutePath) {
    const absolutePath = backend.absolutePath(reference.path);
    if (absolutePath) {
      return {
        reference,
        absolutePath,
        location: null,
        missingMapping: false,
      };
    }
  }
  return resolveFileHubReference(
    reference,
    state.location,
    state.fileLocations,
    getFileLocationMappings(),
    getFileHubMappings(),
  );
}

export function getResolvedFileHub(note: Note): ResolvedFileHub | null {
  return resolvedHub(note);
}

export async function getFileHubStatus(id: string): Promise<FileHubStatus | null> {
  const note = state.notes.find((candidate) => candidate.id === id);
  const resolved = note ? resolvedHub(note) : null;
  if (!resolved) return null;
  if (resolved.reference.kind === "vault" && resolved.reference.path && backend?.kind !== "desktop") {
    return { resolved, exists: !!backend && await backend.exists(resolved.reference.path), size: null, modifiedAt: note?.updatedAt ?? null };
  }
  if (!resolved.absolutePath) {
    return { resolved, exists: false, size: null, modifiedAt: null };
  }
  const driveLocation = parseGoogleDriveLocation(resolved.absolutePath);
  if (driveLocation) {
    try {
      const file = await findDriveFile(
        driveTransport(driveLocation.accountId),
        driveLocation.folderId,
        driveLocation.path,
      );
      return {
        resolved,
        exists: Boolean(file),
        size: file?.size ? Number(file.size) : null,
        modifiedAt: file?.modifiedTime ?? null,
      };
    } catch {
      return { resolved, exists: false, size: null, modifiedAt: null };
    }
  }
  try {
    const info = await stat(resolved.absolutePath);
    return {
      resolved,
      exists: info.isFile,
      size: info.size,
      modifiedAt: info.mtime?.toISOString() ?? null,
    };
  } catch {
    return { resolved, exists: false, size: null, modifiedAt: null };
  }
}

const browserDocumentUploads = new Map<string, File>();

export async function chooseDocumentFile(): Promise<string | null> {
  if (!isTauri()) return new Promise((resolve) => {
    const input = document.createElement("input");
    input.type = "file";
    input.addEventListener("change", () => {
      const file = input.files?.[0];
      if (!file) { resolve(null); return; }
      const key = `browser-upload:${crypto.randomUUID()}`;
      browserDocumentUploads.set(key, file);
      resolve(key);
    }, { once: true });
    input.addEventListener("cancel", () => resolve(null), { once: true });
    input.click();
  });
  if (isIOSRuntime()) {
    return (await pickMobileFiles())[0]?.path ?? null;
  }
  const picked = await openDialog({
    title: "Choose a file",
  });
  return typeof picked === "string" ? picked : null;
}

export async function chooseAttachmentFiles(): Promise<string[]> {
  if (!isTauri()) return [];
  if (isIOSRuntime()) return (await pickMobileFiles()).map((file) => file.path);
  const picked = await openDialog({
    multiple: true,
    title: "Attach files to note",
  });
  if (!picked) return [];
  return typeof picked === "string" ? [picked] : picked;
}

/** Creates a note for a document selected from the Files section. */
export async function createFileNote(
  typePath: string[],
  chooseStorage: ChooseFileStorage,
): Promise<Note | null> {
  const target = backend;
  const generation = vaultLoadGeneration;
  let picked: string | null = null;
  try {
    picked = await chooseDocumentFile();
    if (!picked) return null;
    const upload = browserDocumentUploads.get(picked);
    if (!upload && isTauri()) {
      const existing = await findHubForAbsolutePath(picked);
      if (existing) return existing;
    }
    const mode = await chooseStorage(
      upload?.name ?? fileNameFromPath(picked),
      !upload && isTauri(),
    );
    if (!mode || target !== backend || generation !== vaultLoadGeneration) return null;
    return await createFileHubNote(typePath, picked, mode);
  } catch (error) {
    reportError("create file note", error);
    return null;
  } finally {
    if (picked) browserDocumentUploads.delete(picked);
  }
}

/** Creates an app-managed web link outside the vault's note/type hierarchy. */
export async function createLinkNote(
  rawUrl: string,
): Promise<Note | null> {
  const url = normalizeExternalUrl(rawUrl);
  if (!url) return null;
  const existing = state.notes.find(
    (note) => getLinkHubReference(note)?.url === url,
  );
  if (existing) return existing;

  const id = crypto.randomUUID();
  const title = linkDisplayName(url) || "Link";
  const path = `${SAVED_LINKS_DIR}/${id}.md`;
  const content = setZerusState(
    setLinkHubReference(withLinkMarkdown(`# ${title}\n`, url), { id, url }),
    { id },
  );
  const createdAt = new Date().toISOString();
  const note: Note = {
    id,
    path,
    content,
    pinned: false,
    archived: false,
    createdAt,
    updatedAt: createdAt,
  };
  if (!backend) return null;
  try {
    await backend.writeNew(path, content);
    const paths = state.notes
      .filter(isManagedSavedLink)
      .map((candidate) => candidate.path);
    await saveSavedLinkPaths([...paths, path]);
    diskSnapshots.set(id, content);
    setState({ notes: [note, ...state.notes] });
    return note;
  } catch (error) {
    await backend.removeFile(path).catch(() => {});
    reportError("create link", error);
    return null;
  }
}

/** Replaces a saved link's managed URL while preserving its title and notes. */
export function updateSavedLinkUrl(id: string, rawUrl: string): boolean {
  const url = normalizeExternalUrl(rawUrl);
  const note = state.notes.find((candidate) => candidate.id === id);
  const reference = note ? getLinkHubReference(note) : null;
  if (!note || !reference || !url) return false;
  if (
    state.notes.some(
      (candidate) => candidate.id !== id && getLinkHubReference(candidate)?.url === url,
    )
  ) {
    return false;
  }

  const body = withLinkMarkdown(
    withoutLinkMarkdown(noteBody(note.content), reference.url),
    url,
  );
  const content = setLinkHubReference(withBody(note.content, body), {
    ...reference,
    url,
  });
  if (content !== note.content) updateNoteContent(id, content, true);
  return true;
}

/** Files an app-managed saved link into a type while preserving its link identity. */
export async function moveSavedLinkToVault(
  id: string,
  typePath: string[],
): Promise<boolean> {
  if (!backend || !isSafeTypePath(typePath) || state.busyNoteIds.has(id)) {
    return false;
  }
  const initial = state.notes.find((note) => note.id === id);
  if (!initial || !isManagedSavedLink(initial)) return false;
  setNoteBusy(id, true);
  try {
    if (!(await flushUntilIdle(id))) return false;
    const note = state.notes.find((candidate) => candidate.id === id);
    if (!note || !isManagedSavedLink(note)) return false;
    const existedKeys = existingTypeKeys();
    const content = note.content;
    const target = uniquePath(typeKey(typePath), sanitizeFileStem(noteTitle(note)), id);
    await backend.write(target, content);
    const managedSavedLink = note.path.startsWith(`${SAVED_LINKS_DIR}/`);
    const previousSavedLinkPaths = state.notes
      .filter(isManagedSavedLink)
      .map((candidate) => candidate.path);
    const nextSavedLinkPaths = previousSavedLinkPaths.filter(
      (path) => path !== note.path,
    );
    if (managedSavedLink) await saveSavedLinkPaths(nextSavedLinkPaths);
    if (target !== note.path) {
      try {
        await backend.removeFile(note.path);
      } catch (error) {
        if (managedSavedLink) {
          await saveSavedLinkPaths(previousSavedLinkPaths).catch(() => {});
        }
        await backend.removeFile(target).catch(() => {});
        throw error;
      }
    }
    updateNote(id, { path: target, content });
    diskSnapshots.set(id, content);
    saveNoteDisplayState();
    await suggestIconsForNewType(typePath, existedKeys);
    return true;
  } catch (error) {
    reportError("move link to vault", error);
    return false;
  } finally {
    setNoteBusy(id, false);
  }
}

async function findHubForAbsolutePath(
  absolutePath: string,
  exceptId?: string,
): Promise<Note | null> {
  const canonical = normalizeFsPath(await canonicalizeFsPath(absolutePath));
  for (const note of state.notes) {
    if (note.id === exceptId) continue;
    const candidate = resolvedHub(note)?.absolutePath;
    if (!candidate) continue;
    if (normalizeFsPath(await canonicalizeFsPath(candidate)) === canonical) return note;
  }
  return null;
}

/** Creates file metadata and any backup before exposing the new note. */
async function createFileHubNote(
  typePath: string[],
  selectedPath: string,
  mode: FileStorageMode = "external",
): Promise<Note | null> {
  const target = backend;
  if (!target) return null;
  const upload = browserDocumentUploads.get(selectedPath);
  const canonical = upload ? selectedPath : await canonicalizeFsPath(selectedPath);
  if (!upload) {
    const existing = await findHubForAbsolutePath(canonical);
    if (existing) return existing;
  }
  const id = crypto.randomUUID();
  const name = upload?.name ?? fileNameFromPath(canonical);
  const stem = name.replace(/\.[^.]+$/, "") || "Document";
  const draft = { id, path: `${typeKey(typePath.length ? typePath : state.defaultNoteType)}/${sanitizeFileStem(stem)}.md` };
  const staged: string[] = [];
  try {
    let reference: FileHubReference;
    if (upload) {
      if (mode !== "copy" || target.kind !== "browser") return null;
      const path = `.zerus/attachments/${id}/${crypto.randomUUID()}-${name.replace(/[^a-zA-Z0-9._-]/g, "_")}`;
      await target.writeBinary(path, new Uint8Array(await upload.arrayBuffer()));
      staged.push(path);
      reference = { id, name, kind: "vault", path, managed: true };
    } else if (mode === "copy") {
      const path = await copyDocumentIntoVault(draft, canonical);
      staged.push(path);
      reference = { id, name, kind: "vault", path, managed: true };
    } else {
      reference = externalFileHubReference(id, name, canonical);
    }
    let content = setFileHubReference(`# ${stem}\n\n`, reference);
    let backup: NoteAttachment | null = null;
    if (mode === "external-backup") {
      backup = await createFileBackup(draft, canonical);
      staged.push(backup.path!);
      content = appendFileBackup(content, backup);
    }
    const note = await createNote(typePath, content, id);
    if (!note) {
      for (const path of staged) await target.removeFile(path).catch(() => {});
      return null;
    }
    if (reference.kind === "local") setFileHubMapping(id, canonical);
    if (backup) setFileHubMapping(backup.id, canonical);
    return note;
  } catch (error) {
    for (const path of staged) await target.removeFile(path).catch(() => {});
    reportError("create file note", error);
    return null;
  } finally {
    browserDocumentUploads.delete(selectedPath);
  }
}

/**
 * A `local` reference is only a fallback for files outside every mapped
 * location, and its path lives in this device's storage. Once this device can
 * express that path as a vault or location reference, write the portable form
 * into the note so other devices and apps can resolve it too.
 */
function promoteLocalFileHubs() {
  if (state.status !== "ready" || !isTauri()) return;
  const overrides = getFileHubMappings();
  for (const note of state.notes) {
    if (isExternalNote(note) || isTrashed(note)) continue;
    const reference = getFileHubReference(note);
    const path = reference?.kind === "local" ? overrides[reference.id] : undefined;
    if (!reference || !path) continue;
    const next = externalFileHubReference(reference.id, reference.name, path);
    if (next.kind === "local") continue;
    updateNoteContent(note.id, setFileHubReference(note.content, next));
    const saved = state.notes.find((candidate) => candidate.id === note.id);
    // Keep the device override until the note really carries the portable form.
    if (saved && getFileHubReference(saved)?.kind === next.kind) setFileHubMapping(reference.id, null);
  }
}

function externalFileHubReference(id: string, name: string, canonical: string): FileHubReference {
  const vaultPath = state.location ? pathInsideRoot(state.location, canonical) : null;
  const match = mostSpecificLocation(canonical, state.fileLocations, getFileLocationMappings());
  if (vaultPath) return { id, name, kind: "vault", path: vaultPath, managed: false };
  if (match) return { id, name, kind: "location", locationId: match.location.id, path: match.path, managed: false };
  return { id, name, kind: "local", managed: false };
}

async function createFileBackup(note: Pick<Note, "id">, source: string): Promise<NoteAttachment> {
  return {
    id: crypto.randomUUID(), name: fileNameFromPath(source), kind: "vault",
    path: await copyAttachmentIntoVault(note, source), managed: true,
  };
}

function appendFileBackup(content: string, backup: NoteAttachment): string {
  const next = setNoteAttachments(content, [...getNoteAttachments(content), backup]);
  return withBody(next, `${noteBody(next).trimEnd()}\n\nBackup: ${formatAttachmentMarkdown(backup)}\n`);
}

async function copyDocumentIntoVault(note: Pick<Note, "path">, source: string): Promise<string> {
  if (!state.location) throw new Error("The vault is unavailable");
  const dir = note.path.split("/").slice(0, -1).join("/");
  await backend?.mkDir(dir);
  return invoke<string>("copy_file_into_vault", {
    source,
    root: state.location,
    relativeDirectory: dir,
    fileName: fileNameFromPath(source),
  });
}

export async function attachFileToNote(
  id: string,
  selectedPath: string,
  mode: "auto" | "local" | FileStorageMode = "auto",
): Promise<AttachFileResult> {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || isExternalNote(note) || isTrashed(note) || state.busyNoteIds.has(id)) {
    return { status: "failed" };
  }
  const upload = browserDocumentUploads.get(selectedPath);
  if (upload && backend?.kind === "browser") {
    browserDocumentUploads.delete(selectedPath);
    try {
      const path = `.zerus/attachments/${id}/${crypto.randomUUID()}-${upload.name.replace(/[^a-zA-Z0-9._-]/g, "_")}`;
      await backend.writeBinary(path, new Uint8Array(await upload.arrayBuffer()));
      const latest = state.notes.find((candidate) => candidate.id === id);
      if (!latest) return { status: "failed" };
      updateNoteContent(id, setFileHubReference(latest.content, {
        id: getFileHubReference(latest)?.id ?? crypto.randomUUID(), name: upload.name,
        kind: "vault", path, managed: true,
      }));
      return { status: "attached", noteId: id };
    } catch (error) { reportError("attach file", error); return { status: "failed" }; }
  }
  if (!isTauri()) return { status: "failed" };
  const canonical = await canonicalizeFsPath(selectedPath);
  const duplicate = await findHubForAbsolutePath(canonical, id);
  if (duplicate) return { status: "duplicate", noteId: duplicate.id };

  const idValue = getFileHubReference(note)?.id ?? crypto.randomUUID();
  const name = fileNameFromPath(canonical);
  let reference: FileHubReference | null = null;
  const vaultPath = state.location ? pathInsideRoot(state.location, canonical) : null;
  try {
    if (mode === "copy") {
      reference = {
        id: idValue,
        name,
        kind: "vault",
        path: await copyDocumentIntoVault(note, canonical),
        managed: true,
      };
    } else if (vaultPath && mode === "auto") {
      reference = { id: idValue, name, kind: "vault", path: vaultPath, managed: false };
    } else if (mode === "external" || mode === "external-backup") {
      reference = externalFileHubReference(idValue, name, canonical);
    } else if (mode === "local") {
      reference = { id: idValue, name, kind: "local", managed: false };
    } else {
      return { status: "needs-choice", path: canonical };
    }
    const backup = mode === "external-backup" ? await createFileBackup(note, canonical) : null;
    const latest = state.notes.find((candidate) => candidate.id === id);
    if (!latest) return { status: "failed" };
    let content = setFileHubReference(latest.content, reference);
    if (backup) {
      content = appendFileBackup(content, backup);
      setFileHubMapping(backup.id, canonical);
    }
    setFileHubMapping(idValue, reference.kind === "local" ? canonical : null);
    updateNoteContent(id, content);
    return { status: "attached", noteId: id };
  } catch (error) {
    reportError("attach document", error);
    return { status: "failed" };
  }
}

export function detachFileHub(id: string) {
  const note = state.notes.find((candidate) => candidate.id === id);
  const reference = note ? getFileHubReference(note) : null;
  if (!note || !reference) return;
  setFileHubMapping(reference.id, null);
  updateNoteContent(id, removeFileHubReference(note.content));
}

export async function locateFileHub(id: string): Promise<boolean> {
  const note = state.notes.find((candidate) => candidate.id === id);
  const reference = note ? getFileHubReference(note) : null;
  if (!note || !reference) return false;
  const picked = await chooseDocumentFile();
  if (!picked) return false;
  const canonical = await canonicalizeFsPath(picked);
  if (reference.kind === "location" && reference.locationId) {
    const mappedRoot = getFileLocationMappings()[reference.locationId];
    const mappedRelative = mappedRoot ? pathInsideRoot(mappedRoot, canonical) : null;
    if (mappedRelative) {
      updateNoteContent(
        id,
        setFileHubReference(note.content, {
          ...reference,
          name: fileNameFromPath(canonical),
          path: mappedRelative,
        }),
      );
      setFileHubMapping(reference.id, null);
      return true;
    }
    const suffix = `/${reference.path ?? ""}`;
    const normalized = normalizeFsPath(canonical);
    if (reference.path && normalized.endsWith(suffix)) {
      setFileLocationMapping(
        reference.locationId,
        canonical.slice(0, canonical.length - suffix.length),
      );
      setFileHubMapping(reference.id, null);
      return true;
    }
  }
  if (reference.kind === "vault" && state.location) {
    const relative = pathInsideRoot(state.location, canonical);
    if (relative) {
      updateNoteContent(
        id,
        setFileHubReference(note.content, {
          ...reference,
          name: fileNameFromPath(canonical),
          path: relative,
        }),
      );
      return true;
    }
  }
  setFileHubMapping(reference.id, canonical);
  promoteLocalFileHubs();
  return true;
}

export async function openFileHub(
  id: string,
  mode: "preview" | "refresh" = "preview",
): Promise<void> {
  const note = state.notes.find((candidate) => candidate.id === id);
  const reference = note ? getFileHubReference(note) : null;
  if (reference?.kind === "vault" && reference.path && backend?.kind === "browser") {
    try { await exportFileBytes(await backend.readBinary(reference.path), reference.name); }
    catch (error) { reportError("download file", error); }
    return;
  }
  const path = note ? resolvedHub(note)?.absolutePath : null;
  if (!path) return;
  try {
    const driveLocation = parseGoogleDriveLocation(path);
    if (driveLocation) {
      const bytes = await readGoogleDriveLocationFile(driveLocation);
      await openMobileFileData(note ? getFileHubReference(note)?.name ?? "Document" : "Document", bytes);
      return;
    }
    if (isIOSRuntime()) await openMobileFile(path, mode);
    else await openPath(path);
  } catch (error) {
    reportError("open document", error);
  }
}

export async function revealFileHub(id: string): Promise<void> {
  const note = state.notes.find((candidate) => candidate.id === id);
  const path = note ? resolvedHub(note)?.absolutePath : null;
  if (!path) return;
  try {
    await invoke("reveal_in_file_manager", { path });
  } catch (error) {
    reportError("reveal document", error);
  }
}

export async function readFileHubBytes(
  id: string,
  maximumBytes?: number,
): Promise<Uint8Array> {
  const note = state.notes.find((candidate) => candidate.id === id);
  const reference = note ? getFileHubReference(note) : null;
  if (reference?.kind === "vault" && reference.path && backend) {
    const bytes = await backend.readBinary(reference.path);
    if (maximumBytes !== undefined && bytes.length > maximumBytes) throw new Error("This file is too large to preview safely.");
    return bytes;
  }
  const path = note ? resolvedHub(note)?.absolutePath : null;
  if (!path) throw new Error("The file location is not configured on this device.");
  const driveLocation = parseGoogleDriveLocation(path);
  if (driveLocation) {
    return readGoogleDriveLocationFile(driveLocation, maximumBytes);
  }
  if (maximumBytes !== undefined) {
    const info = await stat(path);
    if (info.size > maximumBytes) {
      throw new Error(
        `This HTML file is too large to preview safely (${Math.ceil(info.size / 1024 / 1024)} MB). The limit is ${Math.floor(maximumBytes / 1024 / 1024)} MB.`,
      );
    }
  }
  return readFile(path);
}

async function readGoogleDriveLocationFile(
  location: NonNullable<ReturnType<typeof parseGoogleDriveLocation>>,
  maximumBytes?: number,
): Promise<Uint8Array> {
  const transport = driveTransport(location.accountId);
  const file: DriveFile | null = await findDriveFile(transport, location.folderId, location.path);
  if (!file) throw new Error("This Google Drive file is unavailable or its path is ambiguous.");
  if (file.mimeType.startsWith("application/vnd.google-apps.")) {
    throw new Error("Google Docs files cannot be previewed as ordinary files.");
  }
  const size = file.size ? Number(file.size) : null;
  if (maximumBytes !== undefined && size !== null && size > maximumBytes) {
    throw new Error(
      `This HTML file is too large to preview safely (${Math.ceil(size / 1024 / 1024)} MB). The limit is ${Math.floor(maximumBytes / 1024 / 1024)} MB.`,
    );
  }
  const response = await driveFetch(transport, {
    path: `/drive/v3/files/${file.id}`,
    query: { alt: "media" },
  });
  const bytes = decodeDriveBytes(response.body);
  if (maximumBytes !== undefined && bytes.length > maximumBytes) {
    throw new Error("This HTML file is too large to preview safely.");
  }
  return bytes;
}

function saveFileLocations(locations: FileLocationDefinition[]) {
  setState({ fileLocations: locations });
  if (!backend) return;
  backend
    .write(FILE_LOCATIONS_PATH, serializeFileLocations(locations))
    .catch((error) => reportError("save file locations", error));
}

export function createFileLocation(name: string): string | null {
  const trimmed = name.trim();
  if (!trimmed) return null;
  const location = { id: crypto.randomUUID(), name: trimmed };
  saveFileLocations([...state.fileLocations, location]);
  return location.id;
}

export async function addFileLocation(name: string): Promise<boolean> {
  if (!isTauri()) return false;
  const root = isIOSRuntime()
    ? (await pickMobileFileLocationFolder())?.path ?? null
    : await openDialog({ directory: true, title: `Choose the ${name} folder` });
  if (typeof root !== "string" || !root) return false;
  const id = createFileLocation(name);
  if (!id) return false;
  setFileLocationMapping(id, await canonicalizeFsPath(root));
  return true;
}

export function renameFileLocation(id: string, name: string) {
  const trimmed = name.trim();
  if (!trimmed) return;
  saveFileLocations(
    state.fileLocations.map((location) =>
      location.id === id ? { ...location, name: trimmed } : location,
    ),
  );
}

export async function mapFileLocation(id: string): Promise<boolean> {
  const location = state.fileLocations.find((candidate) => candidate.id === id);
  if (!location || !isTauri()) return false;
  const root = isIOSRuntime()
    ? (await pickMobileFileLocationFolder())?.path ?? null
    : await openDialog({ directory: true, title: `Locate ${location.name}` });
  if (typeof root !== "string" || !root) return false;
  setFileLocationMapping(id, await canonicalizeFsPath(root));
  return true;
}

export function mapGoogleDriveFileLocation(id: string, selection: DriveVaultSelection): boolean {
  if (!isIOSRuntime() || !state.fileLocations.some((candidate) => candidate.id === id)) return false;
  setFileLocationMapping(id, googleDriveLocationRoot(selection));
  return true;
}

export function fileLocationUsages(id: string): Note[] {
  return state.notes.filter((note) => getFileHubReference(note)?.locationId === id);
}

export function removeFileLocation(id: string): boolean {
  if (fileLocationUsages(id).length) return false;
  saveFileLocations(state.fileLocations.filter((location) => location.id !== id));
  setFileLocationMapping(id, null);
  return true;
}

// ---- note attachments -------------------------------------------------------

export type NoteAttachmentMode = "copy" | "external";

function attachmentAbsolutePath(attachment: NoteAttachment): string | null {
  if (attachment.kind === "vault" && attachment.path) {
    return backend?.absolutePath?.(attachment.path) ?? null;
  }
  return getFileHubMappings()[attachment.id] ?? null;
}

async function copyAttachmentIntoVault(
  note: Pick<Note, "id">,
  source: string,
): Promise<string> {
  if (!state.location) throw new Error("The vault is unavailable");
  const directory = `.zerus/attachments/${note.id}`;
  await backend?.mkDir(directory);
  return invoke<string>("copy_file_into_vault", {
    source,
    root: state.location,
    relativeDirectory: directory,
    fileName: fileNameFromPath(source),
  });
}

/** Adds files to a note and returns the references to insert into its body. */
export async function addNoteAttachments(
  noteId: string,
  selectedPaths: string[],
  mode: NoteAttachmentMode,
): Promise<NoteAttachment[]> {
  const initial = state.notes.find((candidate) => candidate.id === noteId);
  if (!initial || isExternalNote(initial) || isTrashed(initial) || !isTauri()) {
    return [];
  }

  const added: NoteAttachment[] = [];
  try {
    for (const selectedPath of selectedPaths) {
      const canonical = await canonicalizeFsPath(selectedPath);
      const current = state.notes.find((candidate) => candidate.id === noteId);
      if (!current) break;
      const existing = getNoteAttachments(current).find((attachment) => {
        const path = attachmentAbsolutePath(attachment);
        const originalPath = getFileHubMappings()[attachment.id];
        return [path, originalPath].some(
          (candidate) =>
            candidate &&
            normalizeFsPath(candidate) === normalizeFsPath(canonical),
        );
      });
      if (existing) {
        added.push(existing);
        continue;
      }

      const id = crypto.randomUUID();
      // Preserve the source mapping even for vault copies so switching back to
      // an external link can restore the original without deleting anything.
      setFileHubMapping(id, canonical);
      const attachment: NoteAttachment =
        mode === "copy"
          ? {
              id,
              name: fileNameFromPath(canonical),
              kind: "vault",
              path: await copyAttachmentIntoVault(current, canonical),
              managed: true,
            }
          : {
              id,
              name: fileNameFromPath(canonical),
              kind: "external",
              managed: false,
            };
      const latest = state.notes.find((candidate) => candidate.id === noteId);
      if (!latest) break;
      updateNoteContent(
        noteId,
        setNoteAttachments(latest.content, [
          ...getNoteAttachments(latest),
          attachment,
        ]),
      );
      added.push(attachment);
    }
  } catch (error) {
    reportError("attach file", error);
  }
  return added;
}

export async function convertNoteAttachment(
  noteId: string,
  attachmentId: string,
  mode: NoteAttachmentMode,
): Promise<boolean> {
  const note = state.notes.find((candidate) => candidate.id === noteId);
  if (!note) return false;
  const attachments = getNoteAttachments(note);
  const index = attachments.findIndex((attachment) => attachment.id === attachmentId);
  if (index < 0) return false;
  const current = attachments[index];
  if (
    (mode === "copy" && current.kind === "vault") ||
    (mode === "external" && current.kind === "external")
  ) {
    return true;
  }

  try {
    let next: NoteAttachment;
    if (mode === "copy") {
      const source = attachmentAbsolutePath(current);
      if (!source) throw new Error("The external file is not available on this device.");
      next = {
        ...current,
        kind: "vault",
        path: await copyAttachmentIntoVault(note, source),
        managed: true,
      };
    } else {
      const mappedSource = getFileHubMappings()[current.id];
      const vaultSource = attachmentAbsolutePath(current);
      const source = mappedSource ?? vaultSource;
      if (!source) throw new Error("The attached file is not available on this device.");
      setFileHubMapping(current.id, source);
      next = { ...current, kind: "external", path: undefined, managed: false };
    }
    const latest = state.notes.find((candidate) => candidate.id === noteId);
    if (!latest) return false;
    const latestAttachments = getNoteAttachments(latest);
    const latestIndex = latestAttachments.findIndex(
      (attachment) => attachment.id === attachmentId,
    );
    if (latestIndex < 0) return false;
    latestAttachments[latestIndex] = next;
    updateNoteContent(noteId, setNoteAttachments(latest.content, latestAttachments));
    return true;
  } catch (error) {
    reportError("change attachment location", error);
    return false;
  }
}

export async function openNoteAttachment(
  noteId: string,
  attachmentId: string,
): Promise<void> {
  const note = state.notes.find((candidate) => candidate.id === noteId);
  const attachment = note
    ? getNoteAttachments(note).find((candidate) => candidate.id === attachmentId)
    : null;
  const path = attachment ? attachmentAbsolutePath(attachment) : null;
  if (!path) return;
  try {
    await invoke("open_file_in_default_app", { path });
  } catch (error) {
    reportError("open attachment", error);
  }
}

export async function revealNoteAttachment(
  noteId: string,
  attachmentId: string,
): Promise<void> {
  const note = state.notes.find((candidate) => candidate.id === noteId);
  const attachment = note
    ? getNoteAttachments(note).find((candidate) => candidate.id === attachmentId)
    : null;
  const path = attachment ? attachmentAbsolutePath(attachment) : null;
  if (!path) return;
  try {
    await invoke("reveal_in_file_manager", { path });
  } catch (error) {
    reportError("reveal attachment", error);
  }
}

// ---- images ------------------------------------------------------------------

const IMAGE_DIR = "assets";

function isNoteTypeDirectory(dir: string): boolean {
  return ![IMAGE_DIR, "_attachments"].some(
    (root) => dir === root || dir.startsWith(`${root}/`),
  );
}

const EXT_BY_MIME: Record<string, string> = {
  "image/png": "png",
  "image/jpeg": "jpg",
  "image/gif": "gif",
  "image/webp": "webp",
  "image/svg+xml": "svg",
  "image/bmp": "bmp",
};

const MIME_BY_EXT: Record<string, string> = {
  png: "image/png",
  jpg: "image/jpeg",
  jpeg: "image/jpeg",
  gif: "image/gif",
  webp: "image/webp",
  svg: "image/svg+xml",
  bmp: "image/bmp",
};

const imageUrlCache = new ImageUrlCache();
const serializeImageMutation = createImageMutationQueue();

function isTrashedImage(value: unknown): value is TrashedImage {
  if (!value || typeof value !== "object") return false;
  const candidate = value as Partial<TrashedImage>;
  return (
    typeof candidate.id === "string" &&
    typeof candidate.name === "string" &&
    typeof candidate.originalPath === "string" &&
    typeof candidate.trashPath === "string" &&
    typeof candidate.deletedAt === "string"
  );
}

async function loadTrashedImages(
  source: VaultBackend,
): Promise<TrashedImage[]> {
  try {
    const parsed = JSON.parse(
      await source.readText(TRASHED_IMAGES_INDEX_PATH),
    ) as unknown;
    return Array.isArray(parsed) ? parsed.filter(isTrashedImage) : [];
  } catch {
    return [];
  }
}

async function persistTrashedImages(
  images = state.trashedImages,
  targetBackend = backend,
) {
  if (!targetBackend) return;
  await targetBackend.write(
    TRASHED_IMAGES_INDEX_PATH,
    JSON.stringify(images, null, 2),
  );
}

function imageFileName(path: string): string {
  const encoded = path.split("/").pop() || "image";
  try {
    return decodeURIComponent(encoded);
  } catch {
    return encoded;
  }
}

function clearImageUrlCache() {
  imageUrlCache.clear();
}

function invalidateImageUrl(path: string) {
  imageUrlCache.invalidate(path);
}

/**
 * Resolves a vault-relative image path to a displayable URL (a blob URL backed
 * by the vault file). Remote URLs pass through untouched.
 */
export function getImageUrl(path: string): Promise<string | null> {
  if (isRemoteUrl(path)) return Promise.resolve(path);
  return imageUrlCache.get(path, async () => {
      if (!backend) return null;
      try {
        const bytes = await backend.readBinary(decodeURI(path));
        const ext = path.split(".").pop()?.toLowerCase() ?? "";
        const type = MIME_BY_EXT[ext] ?? "application/octet-stream";
        return URL.createObjectURL(new Blob([bytes as BlobPart], { type }));
      } catch {
        return null;
      }
    });
}

/** Maps a copied image's display URL back to its current vault asset. */
export function getVaultImagePathForUrl(url: string): string | null {
  return imageUrlCache.pathForUrl(url);
}

/** Opens an embedded image in the platform's default app. */
export async function openImageInDefaultApp(path: string): Promise<boolean> {
  try {
    if (isRemoteUrl(path)) {
      await openExternalUrl(path);
      return true;
    }
    const absolute = backend?.absolutePath?.(decodeURI(path));
    if (absolute) {
      await openPath(absolute);
      return true;
    }
    const url = await getImageUrl(path);
    if (!url) return false;
    window.open(url, "_blank", "noopener,noreferrer");
    return true;
  } catch (error) {
    reportError("open image", error);
    return false;
  }
}

/** Copies the actual image payload rather than its Markdown source. */
export async function copyImageToClipboard(path: string): Promise<boolean> {
  try {
    await writeImageClipboard({ image: getImageUrl(path).then(loadClipboardImage) });
    return true;
  } catch (error) {
    reportError("copy image", error);
    return false;
  }
}

export type TrashImageResult =
  | { kind: "external" | "shared" }
  | { kind: "trashed"; image: TrashedImage };

async function imageIsShared(
  targetBackend: VaultBackend,
  noteId: string,
  path: string,
): Promise<boolean> {
  if (loadedNotesShareImage(state.notes, noteId, path)) return true;
  if (
    targetBackend.kind !== "mobile" ||
    !targetBackend.listNoteEntries ||
    !targetBackend.loadFiles
  ) {
    return false;
  }
  const entries = await targetBackend.listNoteEntries();
  const loadedPaths = new Set(
    state.notes
      .filter((note) => !isExternalNote(note))
      .map((note) => note.path),
  );
  return unloadedNotesReferenceImage(
    targetBackend,
    entries,
    loadedPaths,
    path,
    MOBILE_NOTE_PAGE_SIZE,
  );
}

/** Moves an unshared vault image into recoverable Zerus Trash. */
export function trashImageForNote(
  noteId: string,
  path: string,
  markdown?: string,
): Promise<TrashImageResult> {
  return serializeImageMutation(() =>
    performTrashImageForNote(noteId, path, markdown),
  );
}

async function performTrashImageForNote(
  noteId: string,
  path: string,
  markdown?: string,
): Promise<TrashImageResult> {
  const targetBackend = backend;
  if (!targetBackend || isRemoteUrl(path)) return { kind: "external" };
  if (await imageIsShared(targetBackend, noteId, path)) {
    return { kind: "shared" };
  }
  if (backend !== targetBackend) throw new Error("Vault changed while removing image.");
  const originalPath = decodeURI(path);
  if (!(await targetBackend.exists(originalPath))) return { kind: "external" };

  const name = imageFileName(path);
  const dot = name.lastIndexOf(".");
  const stem = dot > 0 ? name.slice(0, dot) : name;
  const extension = dot > 0 ? name.slice(dot) : "";
  let trashPath = `${TRASH_DIR}/assets/${name}`;
  for (
    let suffix = 2;
    await targetBackend.exists(trashPath);
    suffix += 1
  ) {
    trashPath = `${TRASH_DIR}/assets/${stem}-${suffix}${extension}`;
  }
  if (backend !== targetBackend) throw new Error("Vault changed while removing image.");
  const image: TrashedImage = {
    id: crypto.randomUUID(),
    name,
    originalPath: path,
    trashPath,
    deletedAt: new Date().toISOString(),
    noteId,
    markdown,
  };
  const previousImages = state.trashedImages;
  const trashedImages = [image, ...previousImages];
  await moveImageWithRollback(
    targetBackend,
    originalPath,
    trashPath,
    () => persistTrashedImages(trashedImages, targetBackend),
  );
  if (backend !== targetBackend) {
    await moveImageWithRollback(
      targetBackend,
      trashPath,
      originalPath,
      () => persistTrashedImages(previousImages, targetBackend),
    );
    throw new Error("Vault changed while removing image.");
  }
  invalidateImageUrl(path);
  setState({ trashedImages });
  return { kind: "trashed", image };
}

/** Restores a recoverable image to its original vault path. */
export function restoreTrashedImage(
  id: string,
  options: { reattach?: boolean } = {},
): Promise<boolean> {
  return serializeImageMutation(() => performRestoreTrashedImage(id, options));
}

async function performRestoreTrashedImage(
  id: string,
  options: { reattach?: boolean },
): Promise<boolean> {
  const targetBackend = backend;
  if (!targetBackend) return false;
  const image = state.trashedImages.find((candidate) => candidate.id === id);
  const originalPath = image ? decodeURI(image.originalPath) : "";
  if (!image || (await targetBackend.exists(originalPath))) {
    return false;
  }
  try {
    const previousImages = state.trashedImages;
    const trashedImages = state.trashedImages.filter(
      (candidate) => candidate.id !== id,
    );
    await moveImageWithRollback(
      targetBackend,
      image.trashPath,
      originalPath,
      () => persistTrashedImages(trashedImages, targetBackend),
    );
    if (backend !== targetBackend) {
      await moveImageWithRollback(
        targetBackend,
        originalPath,
        image.trashPath,
        () => persistTrashedImages(previousImages, targetBackend),
      );
      return false;
    }
    invalidateImageUrl(image.originalPath);
    invalidateImageUrl(image.trashPath);
    setState({ trashedImages });
    if (options.reattach !== false && image.noteId && image.markdown) {
      const note = state.notes.find((candidate) => candidate.id === image.noteId);
      if (note && imageReferenceCount(note.content, image.originalPath) === 0) {
        const body = noteBody(note.content);
        const separator = body.length === 0 || body.endsWith("\n\n")
          ? ""
          : body.endsWith("\n")
            ? "\n"
            : "\n\n";
        updateNoteContent(
          note.id,
          withBody(note.content, `${body}${separator}${image.markdown}`),
        );
      }
    }
    return true;
  } catch (error) {
    reportError("restore image", error);
    return false;
  }
}

export function deleteTrashedImageForever(id: string): Promise<boolean> {
  return serializeImageMutation(() => performDeleteTrashedImageForever(id));
}

async function performDeleteTrashedImageForever(
  id: string,
): Promise<boolean> {
  const targetBackend = backend;
  if (!targetBackend) return false;
  const image = state.trashedImages.find((candidate) => candidate.id === id);
  if (!image) return false;
  try {
    if (await targetBackend.exists(image.trashPath)) {
      await targetBackend.removeFile(image.trashPath);
    }
    const trashedImages = state.trashedImages.filter(
      (candidate) => candidate.id !== id,
    );
    await persistTrashedImages(trashedImages, targetBackend);
    if (backend !== targetBackend) return false;
    invalidateImageUrl(image.trashPath);
    setState({ trashedImages });
    return true;
  } catch (error) {
    reportError("delete image", error);
    return false;
  }
}

/** Permanently removes a newly saved image that never made it into a note. */
export function discardUnsavedImage(path: string): Promise<void> {
  return serializeImageMutation(() => performDiscardUnsavedImage(path));
}

async function performDiscardUnsavedImage(path: string): Promise<void> {
  try {
    const targetBackend = backend;
    if (!targetBackend || isRemoteUrl(path)) return;
    if (await imageIsShared(targetBackend, "", path)) return;
    if (backend !== targetBackend) return;
    const decodedPath = decodeURI(path);
    if (await targetBackend.exists(decodedPath)) {
      await targetBackend.removeFile(decodedPath);
    }
    invalidateImageUrl(path);
  } catch (error) {
    reportError("discard unsaved image", error);
  }
}

/** Reads a vault-relative image for a provider request. */
export async function readVaultImage(path: string): Promise<Uint8Array | null> {
  if (!backend || isRemoteUrl(path)) return null;
  try {
    return await backend.readBinary(decodeURI(path));
  } catch {
    return null;
  }
}

/**
 * Saves pasted/dropped image bytes into the vault's assets folder and returns
 * the vault-relative path to reference from markdown, or null on failure.
 */
export function savePastedImage(
  bytes: Uint8Array,
  mime: string,
): Promise<string | null> {
  const targetBackend = backend;
  return serializeImageMutation(() => performSavePastedImage(bytes, mime, targetBackend));
}

async function performSavePastedImage(
  bytes: Uint8Array,
  mime: string,
  targetBackend: VaultBackend | null,
): Promise<string | null> {
  if (!targetBackend || backend !== targetBackend) return null;
  const ext = EXT_BY_MIME[mime] ?? "png";
  const stamp = new Date()
    .toISOString()
    .replace(/[-:]/g, "")
    .replace("T", "-")
    .slice(0, 15);
  let path = "";
  for (let n = 0; ; n++) {
    path = `${IMAGE_DIR}/pasted-${stamp}${n === 0 ? "" : `-${n}`}.${ext}`;
    if (!(await targetBackend.exists(path))) break;
  }
  try {
    if (backend !== targetBackend)
      throw new Error("Vault changed while saving image.");
    await targetBackend.writeBinary(path, bytes);
  } catch (error) {
    reportError("save image", error);
    return null;
  }
  return path;
}

// ---- note properties & per-type definitions ---------------------------------

let migratingLegacyRelations = false;

function saveSchemas(schemas: PropertySchemas) {
  setState({ schemas });
  if (!backend || migratingLegacyRelations) return;
  backend
    .write(SCHEMAS_PATH, JSON.stringify(schemas, null, 2))
    .catch((error) => reportError("save property definitions", error));
}

function notesOfType(ownerKey: string): Note[] {
  return notesOfTypeKey(state.notes, ownerKey);
}

function schemaOwnerKey(typeKeyOrPath: string): string {
  return typeKeyOrPath
    .split("/")
    .map((segment) => segment.trim())
    .filter(Boolean)
    .join("/");
}

export function addTypeProperty(typeKeyOrPath: string, def: PropertyDef) {
  if (isReservedZerusProperty(def.name)) return;
  const ownerKey = schemaOwnerKey(typeKeyOrPath);
  const defs = state.schemas[ownerKey] ?? [];
  if (defs.some((d) => d.name.toLowerCase() === def.name.toLowerCase())) return;
  saveSchemas({ ...state.schemas, [ownerKey]: [...defs, def] });
}

/** Edits a property definition; a rename migrates the key in every note of the type. */
export function updateTypeProperty(
  typeKeyOrPath: string,
  oldName: string,
  def: PropertyDef,
) {
  if (isReservedZerusProperty(def.name)) return;
  const ownerKey = schemaOwnerKey(typeKeyOrPath);
  const defs = state.schemas[ownerKey] ?? [];
  const idx = defs.findIndex(
    (d) => d.name.toLowerCase() === oldName.toLowerCase(),
  );
  if (idx < 0) return;
  const collides = defs.some(
    (d, i) => i !== idx && d.name.toLowerCase() === def.name.toLowerCase(),
  );
  if (collides) return;
  const affectedNotes = notesOfType(ownerKey).filter(
    (note) =>
      propertyDefinitionOwner(
        noteTypePath(note),
        state.schemas,
        oldName,
      ) === ownerKey,
  );
  const next = defs.slice();
  next[idx] = def;
  let schemas = { ...state.schemas, [ownerKey]: next };
  if (def.type === "relation" && def.relationPairId) {
    schemas = Object.fromEntries(
      Object.entries(schemas).map(([key, definitions]) => [
        key,
        definitions.map((candidate) =>
          candidate.type === "relation" &&
          candidate.relationPairId === def.relationPairId &&
          !(key === ownerKey && candidate.name.toLowerCase() === def.name.toLowerCase())
            ? { ...candidate, relationHidden: Boolean(def.relationInverseHidden) }
            : candidate,
        ),
      ]),
    );
  }
  saveSchemas(schemas);
  if (def.name !== oldName || (def.type === "list" && !def.listMultiple)) {
    for (const note of affectedNotes) {
      let migrated = note.content;
      if (def.type === "list" && !def.listMultiple) {
        const values = getNoteProperties(migrated);
        const existingKey = Object.keys(values).find(
          (key) => key.toLowerCase() === oldName.toLowerCase(),
        );
        if (existingKey) {
          migrated = setContentProperty(
            migrated,
            existingKey,
            listPropertyValue(listSelections(values[existingKey]), false),
          );
        }
      }
      if (def.name !== oldName) {
        migrated = renameContentProperty(migrated, oldName, def.name);
      }
      if (migrated !== note.content) updateNoteContent(note.id, migrated);
    }
  }
}

/** Deletes a property from the type and strips its value from the type's notes. */
export function removeTypeProperty(typeKeyOrPath: string, name: string) {
  const ownerKey = schemaOwnerKey(typeKeyOrPath);
  const defs = state.schemas[ownerKey] ?? [];
  const next = defs.filter((d) => d.name.toLowerCase() !== name.toLowerCase());
  if (next.length === defs.length) return;
  const affectedNotes = notesOfType(ownerKey).filter(
    (note) =>
      propertyDefinitionOwner(noteTypePath(note), state.schemas, name) ===
      ownerKey,
  );
  const schemas = { ...state.schemas };
  if (next.length) schemas[ownerKey] = next;
  else delete schemas[ownerKey];
  saveSchemas(schemas);
  for (const note of affectedNotes) {
    if (propertyDefinitionOwner(noteTypePath(note), schemas, name) !== null) {
      continue;
    }
    const stripped = setContentProperty(note.content, name, null);
    if (stripped !== note.content) updateNoteContent(note.id, stripped);
  }
}

/** Sets (or with `null`, clears) one property value in a note's frontmatter. */
function setNotePropertyRaw(
  id: string,
  name: string,
  value: PropertyValue | null,
) {
  if (isReservedZerusProperty(name)) return;
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note) return;
  const next = setContentProperty(note.content, name, value);
  if (next !== note.content) updateNoteContent(id, next);
}

function propertyValueFor(note: Note, name: string): PropertyValue | undefined {
  const properties = getNoteProperties(note.content);
  const key = Object.keys(properties).find(
    (candidate) => candidate.toLowerCase() === name.toLowerCase(),
  );
  return key === undefined ? undefined : properties[key];
}

function relationReferences(value: PropertyValue | undefined, noteId: string): boolean {
  if (value == null || value === "") return false;
  const resolve = createNoteResolver(state.notes);
  return (Array.isArray(value) ? value : [value]).some(
    (reference) => resolve(String(reference))?.id === noteId,
  );
}

function relationTargetIds(value: PropertyValue | null | undefined): Set<string> {
  const resolve = createNoteResolver(state.notes);
  return new Set(
    (value == null || value === "" ? [] : Array.isArray(value) ? value : [value])
      .map((reference) => resolve(String(reference))?.id)
      .filter((id): id is string => Boolean(id)),
  );
}

function replaceSchemaDefinition(
  ownerKey: string,
  oldName: string,
  definition: PropertyDef,
) {
  const definitions = state.schemas[ownerKey] ?? [];
  const index = definitions.findIndex(
    (candidate) => candidate.name.toLowerCase() === oldName.toLowerCase(),
  );
  if (index < 0) return;
  const next = definitions.slice();
  next[index] = definition;
  saveSchemas({ ...state.schemas, [ownerKey]: next });
}

function effectiveRelationEntry(note: Note, name: string) {
  return effectivePropertyDefinitions(noteTypePath(note), state.schemas).find(
    ({ def }) =>
      def.type === "relation" && def.name.toLowerCase() === name.toLowerCase(),
  );
}

function pairedRelationEntry(note: Note, pairId: string) {
  return effectivePropertyDefinitions(noteTypePath(note), state.schemas).find(
    ({ def }) => def.type === "relation" && def.relationPairId === pairId,
  );
}

function legacyReverseEntry(target: Note, source: Note) {
  return effectivePropertyDefinitions(noteTypePath(target), state.schemas).find(
    ({ def }) =>
      def.type === "relation" &&
      !def.relationPairId &&
      relationReferences(propertyValueFor(target, def.name), source.id),
  );
}

function ensureRelationPair(note: Note, name: string) {
  const entry = effectiveRelationEntry(note, name);
  if (!entry || entry.def.type !== "relation") return null;
  if (entry.def.relationPairId) return entry;
  const definition = { ...entry.def, relationPairId: crypto.randomUUID() };
  replaceSchemaDefinition(entry.ownerKey, entry.def.name, definition);
  return { ...entry, def: definition };
}

function ensureReverseDefinition(source: Note, target: Note, sourceDef: PropertyDef) {
  const pairId = sourceDef.relationPairId;
  if (!pairId) return null;
  const paired = pairedRelationEntry(target, pairId);
  if (paired) return paired;

  const legacy = legacyReverseEntry(target, source);
  if (legacy) {
    const definition = {
      ...legacy.def,
      relationPairId: pairId,
      relationHidden: Boolean(sourceDef.relationInverseHidden),
    };
    replaceSchemaDefinition(legacy.ownerKey, legacy.def.name, definition);
    return { ...legacy, def: definition };
  }

  const reverse = reciprocalRelation(source, target, state.schemas, pairId);
  if (!reverse) return null;
  const definition = {
    ...reverse.definition,
    relationPairId: pairId,
    relationHidden: Boolean(sourceDef.relationInverseHidden),
  };
  if (reverse.createDefinition) {
    const ownerKey = noteTypePath(target).join("/");
    addTypeProperty(ownerKey, definition);
    return { ownerKey, def: definition };
  }
  const existing = effectiveRelationEntry(target, reverse.definition.name);
  if (!existing) return null;
  replaceSchemaDefinition(existing.ownerKey, existing.def.name, definition);
  return { ...existing, def: definition };
}

function removeReverseReference(source: Note, target: Note, pairId: string) {
  const entry = pairedRelationEntry(target, pairId) ?? legacyReverseEntry(target, source);
  if (!entry) return;
  if (!entry.def.relationPairId) {
    replaceSchemaDefinition(entry.ownerKey, entry.def.name, {
      ...entry.def,
      relationPairId: pairId,
    });
  }
  const value = propertyValueFor(target, entry.def.name);
  const resolve = createNoteResolver(state.notes);
  const remaining = (value == null || value === "" ? [] : Array.isArray(value) ? value : [value])
    .filter((reference) => resolve(String(reference))?.id !== source.id)
    .map(String);
  setNotePropertyRaw(
    target.id,
    entry.def.name,
    remaining.length ? (entry.def.relationMultiple ? remaining : remaining[0]) : null,
  );
}

function addReverseReference(source: Note, target: Note, sourceDef: PropertyDef) {
  const entry = ensureReverseDefinition(source, target, sourceDef);
  if (!entry) return;
  const value = propertyValueFor(target, entry.def.name);
  if (relationReferences(value, source.id)) return;
  const values = value == null || value === "" ? [] : Array.isArray(value) ? value.map(String) : [String(value)];
  const reference = noteReference(source);
  // Older schemas may have a single-note inverse shared by several sources.
  // Preserve its existing references when bringing the relation into sync.
  const multiple = Boolean(entry.def.relationMultiple || values.length);
  if (multiple && !entry.def.relationMultiple) {
    replaceSchemaDefinition(entry.ownerKey, entry.def.name, {
      ...entry.def,
      relationMultiple: true,
    });
  }
  setNotePropertyRaw(
    target.id,
    entry.def.name,
    multiple ? [...values, reference] : reference,
  );
}

/** Upgrade populated legacy fields once; paired edits own subsequent synchronization. */
function migrateLegacyRelations() {
  if (state.hasMoreNotes || closingAfterFlush || migratingLegacyRelations) return;
  const schemasBefore = state.schemas;
  const legacy = state.notes.flatMap((note) =>
    noteBulkBlockReason(note.id) ? [] : effectivePropertyDefinitions(noteTypePath(note), state.schemas)
      .filter(({ def }) => def.type === "relation" && !def.relationPairId)
      .map(({ def }) => ({ sourceId: note.id, name: def.name })),
  );
  migratingLegacyRelations = true;
  try {
    for (const { sourceId, name } of legacy) {
      const source = state.notes.find((note) => note.id === sourceId);
      if (!source) continue;
      const targets = [...relationTargetIds(propertyValueFor(source, name))]
        .filter((id) => id !== sourceId && !noteBulkBlockReason(id));
      if (!targets.length) continue;
      const paired = ensureRelationPair(source, name);
      if (!paired) continue;
      for (const targetId of targets) {
        const target = state.notes.find((note) => note.id === targetId);
        if (target) addReverseReference(source, target, paired.def);
      }
    }
  } finally {
    migratingLegacyRelations = false;
    if (state.schemas !== schemasBefore) saveSchemas(state.schemas);
  }
}

/** Sets a property and keeps paired relation values synchronized in both notes. */
export function setNoteProperty(
  id: string,
  name: string,
  value: PropertyValue | null,
) {
  if (isReservedZerusProperty(name)) return;
  const source = state.notes.find((note) => note.id === id);
  if (!source) return;
  const relation = ensureRelationPair(source, name);
  if (!relation) {
    setNotePropertyRaw(id, name, value);
    return;
  }

  const before = relationTargetIds(propertyValueFor(source, name));
  const after = relationTargetIds(value);
  setNotePropertyRaw(id, name, value);
  for (const targetId of before) {
    if (after.has(targetId)) continue;
    const target = state.notes.find((note) => note.id === targetId);
    if (target) removeReverseReference(source, target, relation.def.relationPairId!);
  }
  for (const targetId of after) {
    const target = state.notes.find((note) => note.id === targetId);
    if (target) addReverseReference(source, target, relation.def);
  }
}

/** Backwards-compatible helper for callers that only know the two note IDs. */
export function ensureReciprocalRelation(sourceId: string, targetId: string) {
  const source = state.notes.find((note) => note.id === sourceId);
  const target = state.notes.find((note) => note.id === targetId);
  if (!source || !target) return;
  const entry = effectivePropertyDefinitions(noteTypePath(source), state.schemas).find(
    ({ def }) => def.type === "relation" && relationReferences(propertyValueFor(source, def.name), target.id),
  );
  if (!entry) return;
  const paired = ensureRelationPair(source, entry.def.name);
  if (paired) addReverseReference(source, target, paired.def);
}

/** Replaces the note body from the editor, preserving frontmatter properties. */
export function updateNoteBody(id: string, body: string) {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note) return;
  const next = withBody(note.content, body);
  if (next !== note.content) updateNoteContent(id, next, true);
}

/** Agent writes are exact, scoped changes. Do not stabilize unrelated notes on rename. */
export async function writeAgentNoteContent(id: string, expectedContent: string, content: string): Promise<boolean> {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || note.content !== expectedContent || noteBulkBlockReason(id)) return false;
  if (readZerusMetadata(content).id !== id) return false;
  queueNoteContent(id, content, true);
  return flushNoteWrites(id);
}

/** Move only the reviewed note to its exact reviewed destination. */
export async function moveAgentNote(id: string, expectedContent: string, path: string, flags: { pinned?: boolean; archived?: boolean }): Promise<void> {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!backend || !note || note.content !== expectedContent || noteBulkBlockReason(id)) throw new Error("Note changed or cannot be moved.");
  if (!await flushNoteWrites(id)) throw new Error("Pending note edits could not be saved.");
  if (path !== note.path) {
    if (await backend.exists(path)) throw new Error("Destination already exists.");
    await moveNoteWithManagedDocument(note, path);
  }
  const moved = state.notes.find((candidate) => candidate.id === id)!;
  queueNoteContent(id, setZerusState(moved.content, flags));
  updateNote(id, { ...(flags.pinned === undefined ? {} : { pinned: flags.pinned }), ...(flags.archived === undefined ? {} : { archived: flags.archived }) });
  if (!await flushNoteWrites(id)) throw new Error("Note organization could not be saved.");
}

/** Journal undo restores an exact snapshot, or moves a new note to recoverable Trash. */
export async function restoreAgentNote(id: string, expectedContent: string, snapshot: { path: string; content: string; pinned?: boolean; archived?: boolean } | null): Promise<void> {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!backend || !note || note.content !== expectedContent || isExternalNote(note) || state.conflicts[id] || state.busyNoteIds.has(id)) throw new Error("Undo target changed or is unavailable.");
  if (!await flushNoteWrites(id)) throw new Error("Pending note edits could not be saved.");
  if (!snapshot) { await trashNote(id); return; }
  if (snapshot.path !== note.path) {
    if (await backend.exists(snapshot.path)) throw new Error("Original path is occupied.");
    await moveNoteWithManagedDocument(note, snapshot.path);
  }
  queueNoteContent(id, snapshot.content);
  updateNote(id, { pinned: Boolean(snapshot.pinned), archived: Boolean(snapshot.archived) });
  if (!await flushNoteWrites(id)) throw new Error("Undo could not be saved.");
}

// ---- per-type saved views ---------------------------------------------------

function saveTypeViews(typeViews: TypeViewConfigs) {
  setState({ typeViews });
  const targetBackend = backend;
  if (!targetBackend) return;
  typeViewsWriteInFlight = typeViewsWriteInFlight
    .catch(() => undefined)
    .then(async () => {
      if (backend !== targetBackend) return;
      await targetBackend.write(
        TYPE_VIEWS_PATH,
        JSON.stringify(state.typeViews, null, 2),
      );
    })
    .catch((error) => reportError("save type views", error));
}

/** Auto-saves one folder-backed type's active view and configuration. */
export function updateTypeView(
  typeKeyOrPath: string,
  patch: Partial<TypeViewConfig>,
) {
  const ownerKey = schemaOwnerKey(typeKeyOrPath);
  if (!ownerKey) return;
  const current = state.typeViews[ownerKey];
  const next = normalizeTypeViewConfig({ ...current, ...patch });
  saveTypeViews({ ...state.typeViews, [ownerKey]: next });
}

function saveNamedTypeViews(savedTypeViews: SavedTypeViews) {
  setState({ savedTypeViews });
  const targetBackend = backend;
  if (!targetBackend) return;
  savedTypeViewsWriteInFlight = savedTypeViewsWriteInFlight
    .catch(() => undefined)
    .then(async () => {
      if (backend !== targetBackend) return;
      await targetBackend.write(
        SAVED_TYPE_VIEWS_PATH,
        JSON.stringify(state.savedTypeViews, null, 2),
      );
    })
    .catch((error) => reportError("save named type views", error));
}

/** Saves the current portable type view under a user-provided name. */
export function saveTypeViewPreset(
  typeKeyOrPath: string,
  name: string,
  config: TypeViewConfig,
): SavedTypeView | null {
  const ownerKey = schemaOwnerKey(typeKeyOrPath);
  const normalizedName = name.trim();
  if (!ownerKey || !normalizedName) return null;
  const existing = state.savedTypeViews[ownerKey] ?? [];
  const nameMatch = existing.find(
    (view) => view.name.toLocaleLowerCase() === normalizedName.toLocaleLowerCase(),
  );
  const next: SavedTypeView = {
    id: nameMatch?.id ?? crypto.randomUUID(),
    name: normalizedName,
    config: normalizeTypeViewConfig(config),
  };
  const views = nameMatch
    ? existing.map((view) => (view.id === nameMatch.id ? next : view))
    : [...existing, next];
  saveNamedTypeViews({ ...state.savedTypeViews, [ownerKey]: views });
  return next;
}

/** Deletes a named preset while preserving the type's active configuration. */
export function deleteTypeViewPreset(typeKeyOrPath: string, viewId: string) {
  const ownerKey = schemaOwnerKey(typeKeyOrPath);
  const existing = state.savedTypeViews[ownerKey];
  if (!existing?.some((view) => view.id === viewId)) return;
  const remaining = existing.filter((view) => view.id !== viewId);
  const savedTypeViews = { ...state.savedTypeViews };
  if (remaining.length) savedTypeViews[ownerKey] = remaining;
  else delete savedTypeViews[ownerKey];
  saveNamedTypeViews(savedTypeViews);
}

// ---- default note type --------------------------------------------------------

let noteDefaultsWrite: Promise<unknown> = Promise.resolve();

/** Read-modify-writes `.zerus/note-defaults.json`, preserving unknown keys. */
function writeNoteDefaultFolder(
  target: VaultBackend,
  defaultFolder: string[] | null,
): Promise<void> {
  const write = noteDefaultsWrite.then(async () => {
    const next = updateNoteDefaultsText(
      await readNoteDefaultsText(target),
      defaultFolder,
    );
    if (next !== null) await target.write(NOTE_DEFAULTS_PATH, next);
  });
  noteDefaultsWrite = write.catch(() => undefined);
  return write;
}

/** Effective type for notes created outside a type in the open vault. */
export function getDefaultNoteType(): string[] {
  return state.defaultNoteType;
}

/**
 * Saves the vault-wide default type shared by every device, or with `null`
 * removes it so the default falls back (Inbox folder, then "Notes").
 */
export async function setDefaultNoteType(typePath: string[] | null): Promise<boolean> {
  const target = backend;
  if (!target) return false;
  const next = typePath?.length ? [...typePath] : null;
  const previous = state.noteDefaultFolder;
  setState({ noteDefaultFolder: next });
  try {
    await writeNoteDefaultFolder(target, next);
    return true;
  } catch (error) {
    if (backend === target && state.noteDefaultFolder === next) {
      setState({ noteDefaultFolder: previous });
    }
    reportError("save the default type", error);
    return false;
  }
}

/** Copies this device's legacy default into the vault file once. */
async function migrateLegacyDefaultNoteType(
  target: VaultBackend,
  isCurrent: () => boolean,
): Promise<void> {
  const legacy = legacyDefaultNoteFolder;
  if (!shouldMigrateLegacyDefault(state.noteDefaultFolder, legacy)) return;
  try {
    await writeNoteDefaultFolder(target, legacy);
  } catch (error) {
    reportError("move the default type into the vault", error);
    return;
  }
  clearLegacyDefaultNoteType(target.location);
  if (!isCurrent()) return;
  legacyDefaultNoteFolder = null;
  if (!state.noteDefaultFolder) setState({ noteDefaultFolder: legacy });
}

// ---- type icons ---------------------------------------------------------------

function saveTypeIcons(typeIcons: TypeIcons) {
  setState({ typeIcons });
  if (!backend) return;
  backend
    .write(TYPE_ICONS_PATH, JSON.stringify(typeIcons, null, 2))
    .catch((error) => reportError("save type icons", error));
}

/** Sets (or with `null`, resets to the default folder) a type's icon. */
export function setTypeIcon(typePath: string[], icon: string | null) {
  const key = typeKey(typePath);
  if (!key) return;
  const typeIcons = { ...state.typeIcons };
  if (icon) typeIcons[key] = icon;
  else delete typeIcons[key];
  saveTypeIcons(typeIcons);
}

/**
 * Guesses icons for type levels that didn't exist before (e.g. creating
 * "work/recipes" suggests for both "work" and "work/recipes" if both are new).
 * Never touches types that already existed or already have an icon.
 */
async function suggestIconsForNewType(
  typePath: string[],
  existedKeys: Set<string>,
) {
  const suggestions: Array<[string, string]> = [];
  for (let depth = 1; depth <= typePath.length; depth++) {
    const key = typeKey(typePath.slice(0, depth));
    if (existedKeys.has(key) || state.typeIcons[key]) continue;
    const suggested = await suggestIconForType(typePath[depth - 1]);
    if (suggested) suggestions.push([key, suggested]);
  }
  if (!suggestions.length) return;
  const typeIcons = { ...state.typeIcons };
  for (const [key, icon] of suggestions) {
    if (!typeIcons[key]) typeIcons[key] = icon;
  }
  saveTypeIcons(typeIcons);
}

function existingTypeKeys(): Set<string> {
  return new Set(
    getAllTypePaths(state.notes, state.extraTypes).map((path) => typeKey(path)),
  );
}

// ---- type operations ---------------------------------------------------------

/**
 * Creates a type (a folder) without putting any note in it — empty types are
 * fine and show up in the sidebar with a count of 0.
 */
export async function createType(typePath: string[]): Promise<boolean> {
  if (!backend || !typePath.length) return false;
  const key = typeKey(typePath);
  const existedKeys = existingTypeKeys();
  try {
    await backend.mkDir(key);
  } catch (error) {
    reportError("create type", error);
    return false;
  }
  if (!state.extraTypes.some((path) => typeKey(path) === key)) {
    setState({ extraTypes: [...state.extraTypes, typePath] });
  }
  await suggestIconsForNewType(typePath, existedKeys);
  return true;
}

/**
 * Deletes a type (and its sub-types): every note in it is moved to Trash
 * first — recoverable via restore — then the now-empty folder is removed.
 */
export async function deleteType(typePath: string[]): Promise<boolean> {
  if (!backend || !typePath.length) return false;
  const key = typeKey(typePath);
  await flushAll();
  for (const note of notesOfType(key)) {
    await trashNote(note.id);
  }
  try {
    await backend.removeDir(key);
  } catch (error) {
    reportError("delete type", error);
    return false;
  }
  const schemas = { ...state.schemas };
  let schemasChanged = false;
  for (const schemaKey of Object.keys(schemas)) {
    if (schemaKey === key || schemaKey.startsWith(`${key}/`)) {
      delete schemas[schemaKey];
      schemasChanged = true;
    }
  }
  if (schemasChanged) saveSchemas(schemas);
  const typeIcons = { ...state.typeIcons };
  let iconsChanged = false;
  for (const iconKey of Object.keys(typeIcons)) {
    if (iconKey === key || iconKey.startsWith(`${key}/`)) {
      delete typeIcons[iconKey];
      iconsChanged = true;
    }
  }
  if (iconsChanged) saveTypeIcons(typeIcons);
  const typeViews = { ...state.typeViews };
  let viewsChanged = false;
  for (const viewKey of Object.keys(typeViews)) {
    if (viewKey === key || viewKey.startsWith(`${key}/`)) {
      delete typeViews[viewKey];
      viewsChanged = true;
    }
  }
  if (viewsChanged) saveTypeViews(typeViews);
  const savedTypeViews = { ...state.savedTypeViews };
  let savedViewsChanged = false;
  for (const viewKey of Object.keys(savedTypeViews)) {
    if (viewKey === key || viewKey.startsWith(`${key}/`)) {
      delete savedTypeViews[viewKey];
      savedViewsChanged = true;
    }
  }
  if (savedViewsChanged) saveNamedTypeViews(savedTypeViews);
  setState({
    extraTypes: state.extraTypes.filter((path) => {
      const otherKey = typeKey(path);
      return otherKey !== key && !otherKey.startsWith(`${key}/`);
    }),
  });
  return true;
}

/**
 * Renames (and/or moves) a type: renames its folder on disk, then updates
 * every note path, sub-type, property schema, and relation reference under
 * the old key so nothing is left pointing at the stale path.
 */
export async function renameType(
  oldPath: string[],
  newPath: string[],
): Promise<boolean> {
  if (!backend || !oldPath.length || !newPath.length) return false;
  const oldKey = typeKey(oldPath);
  const newKey = typeKey(newPath);
  if (oldKey === newKey) return true;
  const collides = getAllTypePaths(state.notes, state.extraTypes).some(
    (path) => typeKey(path) === newKey,
  );
  if (collides) {
    reportError("rename type", `a type named "${newKey}" already exists`);
    return false;
  }
  await flushAll();
  try {
    await backend.renameDir(oldKey, newKey);
  } catch (error) {
    reportError("rename type", error);
    return false;
  }

  const oldPrefix = `${oldKey}/`;
  const newPrefix = `${newKey}/`;
  const remapKey = (key: string): string =>
    key === oldKey ? newKey : newPrefix + key.slice(oldPrefix.length);

  const notes = state.notes.map((note) =>
    note.path.startsWith(oldPrefix)
      ? { ...note, path: newPrefix + note.path.slice(oldPrefix.length) }
      : note,
  );

  const extraTypes = state.extraTypes.map((path) => {
    const key = typeKey(path);
    if (key !== oldKey && !key.startsWith(oldPrefix)) return path;
    return remapKey(key).split("/");
  });

  const schemas: PropertySchemas = {};
  let schemasChanged = false;
  for (const [key, defs] of Object.entries(state.schemas)) {
    const migrated = defs.map((def) => {
      if (
        !def.relationTypeKey ||
        (def.relationTypeKey !== oldKey &&
          !def.relationTypeKey.startsWith(oldPrefix))
      ) {
        return def;
      }
      schemasChanged = true;
      return { ...def, relationTypeKey: remapKey(def.relationTypeKey) };
    });
    if (key === oldKey || key.startsWith(oldPrefix)) {
      schemas[remapKey(key)] = migrated;
      schemasChanged = true;
    } else {
      schemas[key] = migrated;
    }
  }

  const typeIcons: TypeIcons = {};
  let iconsChanged = false;
  for (const [key, icon] of Object.entries(state.typeIcons)) {
    if (key === oldKey || key.startsWith(oldPrefix)) {
      typeIcons[remapKey(key)] = icon;
      iconsChanged = true;
    } else {
      typeIcons[key] = icon;
    }
  }

  const typeViews: TypeViewConfigs = {};
  let viewsChanged = false;
  for (const [key, config] of Object.entries(state.typeViews)) {
    if (key === oldKey || key.startsWith(oldPrefix)) {
      typeViews[remapKey(key)] = config;
      viewsChanged = true;
    } else {
      typeViews[key] = config;
    }
  }

  const savedTypeViews: SavedTypeViews = {};
  let savedViewsChanged = false;
  for (const [key, views] of Object.entries(state.savedTypeViews)) {
    if (key === oldKey || key.startsWith(oldPrefix)) {
      savedTypeViews[remapKey(key)] = views;
      savedViewsChanged = true;
    } else {
      savedTypeViews[key] = views;
    }
  }

  setState({ notes, extraTypes });
  saveNoteDisplayState();
  if (schemasChanged) saveSchemas(schemas);
  if (iconsChanged) saveTypeIcons(typeIcons);
  if (viewsChanged) saveTypeViews(typeViews);
  if (savedViewsChanged) saveNamedTypeViews(savedTypeViews);
  return true;
}

// ---- note operations -------------------------------------------------------

export async function createNote(
  typePath: string[] = state.defaultNoteType,
  content = "",
  identity?: string,
): Promise<Note | null> {
  if (!backend) return null;
  const dir = typeKey(typePath.length ? typePath : state.defaultNoteType);
  const stem = sanitizeFileStem(
    content ? noteTitle({ content, path: "" } as Note) : "Untitled",
  );
  const path = uniquePath(dir, stem);
  const id = identity ?? crypto.randomUUID();
  if (state.notes.some((note) => note.id === id)) return null;
  const persistedContent = setZerusState(content, { id });
  const createdAt = new Date().toISOString();
  const note: Note = {
    id,
    path,
    content: persistedContent,
    pinned: false,
    archived: false,
    createdAt,
    updatedAt: createdAt,
  };
  if (!state.hasMoreNotes && !identity) note.content = stabilizeNoteLinks(note, [...state.notes, note], state.schemas);
  try {
    await backend.writeNew(path, note.content);
    diskSnapshots.set(note.id, note.content);
    if (state.isNotePaginationEnabled) {
      mobileNoteEntries.push({
        path,
        createdAt: note.createdAt,
        updatedAt: note.updatedAt,
      });
      sortMobileEntries();
    }
    const summary = state.isNotePaginationEnabled
      ? summarizeMobileEntries(mobileNoteEntries)
      : { totalNoteCount: state.totalNoteCount + 1 };
    setState({ notes: [note, ...state.notes], ...summary });
    saveCurrentStartupCache();
  } catch (error) {
    reportError("create note", error);
    return null;
  }
  return note;
}

/** Creates an independent note in the same folder, retaining linked resources. */
export async function duplicateNote(id: string): Promise<Note | null> {
  if (!backend || state.busyNoteIds.has(id)) return null;
  const initial = state.notes.find((note) => note.id === id);
  if (!initial || isExternalNote(initial) || isTrashed(initial)) return null;
  setNoteBusy(id, true);
  try {
    if (!(await flushUntilIdle(id))) return null;
    const source = state.notes.find((note) => note.id === id);
    if (!source || isExternalNote(source) || isTrashed(source)) return null;
    const copiedId = crypto.randomUUID();
    const createdAt = new Date().toISOString();
    let content = setZerusState(source.content, {
      id: copiedId,
      pinned: false,
      archived: false,
    });
    // A duplicate starts its own revision collection; it cannot inherit the source's commit pointer.
    content = setContentProperty(content, REVISION_TRANSACTION_KEY, null);
    // The duplicate references the same document without taking ownership of it.
    const file = getFileHubReference(source);
    if (file?.managed) content = setFileHubReference(content, { ...file, managed: false });
    const path = await writeUniquePathOnDisk(
      source.path.split("/").slice(0, -1).join("/"),
      `${fileStem(source.path)} copy`,
      content,
    );
    const copied: Note = {
      id: copiedId, path, content, pinned: false, archived: false,
      createdAt, updatedAt: createdAt,
    };
    diskSnapshots.set(copied.id, content);
    if (state.isNotePaginationEnabled) {
      mobileNoteEntries.push({ path, createdAt, updatedAt: createdAt });
      sortMobileEntries();
    }
    const summary = state.isNotePaginationEnabled
      ? summarizeMobileEntries(mobileNoteEntries)
      : { totalNoteCount: state.totalNoteCount + 1 };
    setState({ notes: [copied, ...state.notes], ...summary });
    saveCurrentStartupCache();
    return copied;
  } catch (error) {
    reportError("duplicate note", error);
    return null;
  } finally {
    setNoteBusy(id, false);
  }
}

async function uniqueManagedDocumentPath(
  dir: string,
  name: string,
  currentPath: string,
): Promise<string> {
  if (!backend) throw new Error("The vault is unavailable");
  const dot = name.lastIndexOf(".");
  const stem = dot > 0 ? name.slice(0, dot) : name;
  const extension = dot > 0 ? name.slice(dot) : "";
  const prefix = dir ? `${dir}/` : "";
  for (let index = 0; ; index++) {
    const candidate = `${prefix}${stem}${index === 0 ? "" : ` ${index + 1}`}${extension}`;
    if (candidate === currentPath || !(await backend.exists(candidate))) return candidate;
  }
}

async function moveNoteWithManagedDocument(note: Note, target: string) {
  if (!backend) throw new Error("The vault is unavailable");
  const reference = getFileHubReference(note);
  if (
    !reference?.managed ||
    reference.kind !== "vault" ||
    !reference.path ||
    !(await backend.exists(reference.path))
  ) {
    await backend.move(note.path, target);
    updateNote(note.id, { path: target });
    return;
  }
  const targetDir = target.split("/").slice(0, -1).join("/");
  const documentTarget = await uniqueManagedDocumentPath(
    targetDir,
    fileNameFromPath(reference.path),
    reference.path,
  );
  if (documentTarget === reference.path) {
    await backend.move(note.path, target);
    updateNote(note.id, { path: target });
    return;
  }
  await backend.move(note.path, target);
  try {
    await backend.move(reference.path, documentTarget);
    const content = setFileHubReference(note.content, {
      ...reference,
      path: documentTarget,
    });
    await backend.write(target, content);
    diskSnapshots.set(note.id, content);
    updateNote(note.id, { path: target, content });
  } catch (error) {
    await backend.move(target, note.path).catch(() => {});
    if (await backend.exists(documentTarget)) {
      await backend.move(documentTarget, reference.path).catch(() => {});
    }
    throw error;
  }
}

export async function setNoteType(id: string, typePath: string[]): Promise<boolean> {
  if (!backend || !isSafeTypePath(typePath) || noteBulkBlockReason(id)) return false;
  setNoteBusy(id, true);
  try {
    if (!(await flushNoteWrites(id))) return false;
    const note = state.notes.find((candidate) => candidate.id === id);
    if (!note) return false;
    if (typeKey(noteTypePath(note)) === typeKey(typePath)) return true;
    const existedKeys = existingTypeKeys();
    const schemas = preserveRelationsForTypeMove(note, typePath, state.schemas);
    const target = await uniqueManagedDocumentPath(typeKey(typePath), fileNameFromPath(note.path), note.path);
    await moveNoteWithManagedDocument(note, target);
    if (schemas !== state.schemas) saveSchemas(schemas);
    saveNoteDisplayState();
    await suggestIconsForNewType(typePath, existedKeys);
    return true;
  } catch (error) {
    reportError("move note", error);
    return false;
  } finally {
    setNoteBusy(id, false);
  }
}

export interface NotesMoveResult {
  movedIds: string[];
  skipped: { noteId: string; title: string; reason: string }[];
  failed: { noteId: string; title: string; reason: string }[];
}

export async function moveNotesToType(
  noteIds: string[],
  typePath: string[],
  onProgress?: (completed: number, total: number) => void,
): Promise<NotesMoveResult> {
  const result: NotesMoveResult = { movedIds: [], skipped: [], failed: [] };
  const ids = [...new Set(noteIds)];
  const location = state.location;
  for (const [index, id] of ids.entries()) {
    const note = state.notes.find((candidate) => candidate.id === id);
    const title = note ? noteTitle(note) : "Missing note";
    const reason = !backend || state.location !== location ? "The vault changed or is unavailable"
      : !isSafeTypePath(typePath) ? "Choose a valid destination folder"
      : !note ? "Note is no longer available"
      : isTrashed(note) ? "Note is in Trash"
      : state.loadingNoteIds.has(id) ? "Note is still loading"
      : state.busyNoteIds.has(id) ? "Note is busy"
      : state.conflicts[id] ? "Resolve this note’s conflict first"
      : !isExternalNote(note) && !isManagedSavedLink(note) && typeKey(noteTypePath(note)) === typeKey(typePath)
        ? "Already in this folder" : null;
    if (reason || !note) {
      result.skipped.push({ noteId: id, title, reason: reason ?? "Missing note" });
    } else {
      try {
        const moved = isExternalNote(note)
          ? await moveExternalNoteToVault(id, typePath, { keepSourceImages: true })
          : isManagedSavedLink(note)
            ? await moveSavedLinkToVault(id, typePath)
            : await setNoteType(id, typePath);
        if (moved) result.movedIds.push(id);
        else result.failed.push({ noteId: id, title, reason: "Could not move this note. Check for save errors or conflicts." });
      } catch (error) {
        result.failed.push({ noteId: id, title, reason: error instanceof Error ? error.message : "Could not move this note" });
      }
    }
    onProgress?.(index + 1, ids.length);
  }
  return result;
}

export function setNotePinned(id: string, pinned: boolean) {
  if (state.busyNoteIds.has(id)) return;
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || isExternalNote(note)) return;
  if (note.pinned === pinned) return;
  updateNoteContent(id, setZerusState(note.content, { pinned }));
  updateNote(id, { pinned });
  savePinnedPaths();
}

export function toggleNotePinned(id: string) {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note) return;
  setNotePinned(id, !note.pinned);
}

export function setNoteArchived(id: string, archived: boolean) {
  if (state.busyNoteIds.has(id)) return;
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || isExternalNote(note) || isTrashed(note)) return;
  if (Boolean(note.archived) === archived) return;
  updateNoteContent(
    id,
    setZerusState(note.content, { archived }),
  );
  updateNote(id, { archived });
  saveNoteDisplayState();
}

export function toggleNoteArchived(id: string) {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note) return;
  setNoteArchived(id, !note.archived);
}

/** Why a note cannot safely participate in an app-level bulk mutation. */
export function noteBulkBlockReason(id: string): string | null {
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note) return "Note is no longer available";
  if (isExternalNote(note)) return "External notes cannot be changed in bulk";
  if (isManagedSavedLink(note)) return "Saved links cannot be changed in bulk";
  if (isTrashed(note)) return "Trashed notes cannot be changed in bulk";
  if (state.loadingNoteIds.has(id)) return "Note is still loading";
  if (state.busyNoteIds.has(id)) return "Note is busy";
  if (state.conflicts[id]) return "Note has an unresolved conflict";
  return null;
}

export async function trashNote(id: string) {
  if (!backend || state.busyNoteIds.has(id)) return;
  if (!(await flushAll())) return;
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || isExternalNote(note) || isTrashed(note)) return;
  const dir = [TRASH_DIR, ...noteTypePath(note)].join("/");
  const target = uniquePath(dir, fileStem(note.path), id);
  try {
    await moveNoteWithManagedDocument(note, target);
    updateNote(id, { pinned: false, archived: false });
    saveNoteDisplayState();
  } catch (error) {
    reportError("trash note", error);
  }
}

export async function restoreNote(id: string) {
  if (!backend || state.busyNoteIds.has(id)) return;
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || !isTrashed(note)) return;
  const logical = logicalPath(note);
  const dir = logical.split("/").slice(0, -1).join("/");
  const target = uniquePath(dir, fileStem(logical), id);
  try {
    await moveNoteWithManagedDocument(note, target);
  } catch (error) {
    reportError("restore note", error);
  }
}

export async function deleteNoteForever(id: string) {
  if (!backend || state.busyNoteIds.has(id)) return;
  const note = state.notes.find((candidate) => candidate.id === id);
  if (!note || isExternalNote(note)) return;
  try {
    const reference = getFileHubReference(note);
    if (reference?.managed && reference.kind === "vault" && reference.path) {
      await backend.removeFile(reference.path);
    }
    await backend.removeFile(note.path);
    await purgeRevisionTrash(backend, new Set([id]), false);
    await clearStoredNoteHistory(backend, id).catch((error) =>
      reportError("delete note history", error),
    );
    diskSnapshots.delete(id);
    clearNoteConflict(id);
    removeMobileEntry(note.path);
    const summary = state.isNotePaginationEnabled
      ? summarizeMobileEntries(mobileNoteEntries)
      : {
          totalNoteCount: state.notes.filter(
            (candidate) =>
              candidate.id !== id &&
              !isExternalNote(candidate) &&
              !isTrashed(candidate),
          ).length,
        };
    setState({
      notes: state.notes.filter((candidate) => candidate.id !== id),
      trashedRevisions: state.trashedRevisions.filter((entry) => entry.noteId !== id),
      revisionVersion: state.revisionVersion + 1,
      ...summary,
    });
  } catch (error) {
    reportError("delete note", error);
  }
}

export function emptyTrash(): Promise<void> {
  return serializeImageMutation(performEmptyTrash);
}

async function performEmptyTrash() {
  const targetBackend = backend;
  if (!targetBackend) return;
  if (!(await loadAllNotes()) || !(await flushAll())) return;
  if (backend !== targetBackend || state.busyNoteIds.size) return;
  const trashed = state.notes.filter((note) => isTrashed(note));
  const trashedImages = [...state.trashedImages];
  for (const note of trashed) {
    try {
      const reference = getFileHubReference(note);
      if (reference?.managed && reference.kind === "vault" && reference.path) {
        await targetBackend.removeFile(reference.path);
      }
      await targetBackend.removeFile(note.path);
      await clearStoredNoteHistory(targetBackend, note.id).catch((error) =>
        reportError("delete note history", error),
      );
    } catch (error) {
      reportError("empty trash", error);
      return;
    }
  }
  for (const image of trashedImages) {
    try {
      if (await targetBackend.exists(image.trashPath)) {
        await targetBackend.removeFile(image.trashPath);
      }
    } catch (error) {
      reportError("empty image trash", error);
      return;
    }
  }
  await persistTrashedImages([], targetBackend);
  await purgeRevisionTrash(targetBackend, new Set(trashed.map((note) => note.id)));
  if (backend !== targetBackend) return;
  for (const image of trashedImages) {
    invalidateImageUrl(image.trashPath);
    invalidateImageUrl(image.originalPath);
  }
  setState({
    notes: state.notes.filter((note) => !isTrashed(note)),
    trashedImages: [],
    trashedRevisions: [],
    revisionVersion: state.revisionVersion + 1,
  });
  for (const note of trashed) {
    diskSnapshots.delete(note.id);
    clearNoteConflict(note.id);
  }
}
