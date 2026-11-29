import { PropertiesPaneSettings } from "./PropertiesPaneSections";
import { EditorSettings } from "./EditorSettings";
import { DateFormatSetting } from "./DateFormatSetting";
import { useEffect, useState } from "react";
import {
  Bot,
  CheckCircle2,
  Download,
  FolderCog,
  FolderOpen,
  MapPin,
  RotateCcw,
  Save,
  Trash2,
  TerminalSquare,
} from "@/lib/icons";
import { invoke } from "@tauri-apps/api/core";
import { save as saveDialog } from "@tauri-apps/plugin-dialog";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Switch } from "@/components/ui/switch";
import {
  Tabs,
  TabsContent,
  TabsList,
  TabsTrigger,
} from "@/components/ui/tabs";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import {
  DEFAULT_DARK_THEME,
  DEFAULT_LIGHT_THEME,
  MAX_SAVED_THEME_NAME_LENGTH,
  type AppearanceMode,
  type ThemeSlot,
  type ZerusTheme,
  THEME_PRESETS,
  THEME_TOKENS,
  deleteSavedTheme,
  isValidHex,
  loadSavedThemes,
  loadThemePreferences,
  resolveThemeSlot,
  saveNamedTheme,
  saveThemePreferences,
} from "@/lib/theme";
import {
  DEFAULT_INTERFACE_ZOOM,
  INTERFACE_ZOOM_OPTIONS,
  loadInterfaceZoom,
  saveInterfaceZoom,
  type InterfaceZoom,
} from "@/lib/interface-preferences";
import { noteTitle, typeKey } from "@/lib/note-utils";
import { defaultNoteTypeOptions, FALLBACK_DEFAULT_FOLDER } from "@/lib/note-defaults";
import {
  DEFAULT_NOTE_ALIGNMENT,
  DEFAULT_NOTE_WIDTH,
  loadNoteAlignment,
  loadNoteWidth,
  NOTE_ALIGNMENT_OPTIONS,
  NOTE_WIDTH_OPTIONS,
  saveNoteAlignment,
  saveNoteWidth,
  type NoteAlignment,
  type NoteWidth,
} from "@/lib/note-preferences";
import {
  addFileLocation,
  clearVaultVersionHistory,
  fileLocationUsages,
  getFileLocationMappings,
  mapFileLocation,
  flushPendingWrites,
  getLegacyNoteFlags,
  getVaultBackend,
  refreshVaultFromDisk,
  removeFileLocation,
  renameFileLocation,
  updateVersionHistorySettings,
  useVault,
} from "@/store/notes-store";

/** Hex text field that tolerates partial input while typing. */
function HexInput({
  value,
  onCommit,
}: {
  value: string;
  onCommit: (hex: string) => void;
}) {
  const [draft, setDraft] = useState(value);

  // Follow external changes (color picker, presets, reset)
  useEffect(() => setDraft(value), [value]);

  return (
    <input
      value={draft}
      onChange={(event) => {
        const next = event.target.value;
        setDraft(next);
        if (isValidHex(next)) onCommit(next.trim());
      }}
      onBlur={() => setDraft(value)}
      spellCheck={false}
      className="w-20 rounded-md border border-border bg-transparent px-2 py-1 font-mono text-xs uppercase focus:outline-none focus:ring-1 focus:ring-ring"
    />
  );
}

interface ThemeSettingsDialogProps {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  defaultNoteType: string[];
  hideSubtypeNotes: boolean;
  existingTypePaths: string[][];
  onDefaultNoteTypeChange: (typePath: string[] | null) => void;
  onHideSubtypeNotesChange: (hidden: boolean) => void;
}

interface CliStatus {
  installed: boolean;
  executablePath: string;
  onPath: boolean;
  version: string;
  installedVersion: string | null;
  updateAvailable: boolean;
}

interface SkillInstallStatus {
  agent: string;
  path: string;
  installed: boolean;
  version: string;
  updateAvailable: boolean;
}

const SKILL_AGENTS = [
  { label: "Codex / Agent Skills", value: "codex" },
  { label: "Claude", value: "claude" },
  { label: "Hermes", value: "hermes" },
] as const;

interface MigrationPreview {
  revision: string;
  changedPaths: string[];
  legacyKeysRenamed: number;
  notesScanned: number;
  notesChanged: number;
  idsAdded: number;
  pinnedAdded: number;
  archivedAdded: number;
  blocked: boolean;
  warnings: string[];
}

function checkedMigrationPreview(preview: MigrationPreview): MigrationPreview {
  if (!preview || typeof preview.revision !== "string" || !/^[a-f0-9]{64}$/.test(preview.revision) ||
      !Array.isArray(preview.changedPaths) || !preview.changedPaths.every((path) => typeof path === "string") ||
      !Number.isInteger(preview.legacyKeysRenamed)) {
    throw new Error("This desktop runtime does not support reviewed note preparation. Restart an updated desktop app before preparing note metadata.");
  }
  return preview;
}

interface MetadataReview {
  vaultPath: string;
  pinnedPaths: string[];
  archivedPaths: string[];
  backend: ReturnType<typeof getVaultBackend>;
  preview: MigrationPreview;
}

export function ThemeSettingsDialog({
  open,
  onOpenChange,
  defaultNoteType,
  hideSubtypeNotes,
  existingTypePaths,
  onDefaultNoteTypeChange,
  onHideSubtypeNotesChange,
}: ThemeSettingsDialogProps) {
  const [themePreferences, setThemePreferences] = useState(
    loadThemePreferences,
  );
  const [editingTheme, setEditingTheme] = useState<ThemeSlot>(() =>
    resolveThemeSlot(loadThemePreferences().mode),
  );
  const [savedThemes, setSavedThemes] = useState(loadSavedThemes);
  const [themeName, setThemeName] = useState("");
  const [interfaceZoom, setInterfaceZoom] =
    useState<InterfaceZoom>(loadInterfaceZoom);
  const [noteWidth, setNoteWidth] = useState<NoteWidth>(loadNoteWidth);
  const [noteAlignment, setNoteAlignment] =
    useState<NoteAlignment>(loadNoteAlignment);
  const [locationDraft, setLocationDraft] = useState("");
  const [cliStatus, setCliStatus] = useState<CliStatus | null>(null);
  const [skillStatuses, setSkillStatuses] = useState<Record<string, SkillInstallStatus>>({});
  const [migrationReview, setMigrationReview] = useState<MetadataReview | null>(null);
  const migrationPreview = migrationReview?.preview ?? null;
  const [cliBusy, setCliBusy] = useState(false);
  const [cliMessage, setCliMessage] = useState("");
  const [cliMessageKind, setCliMessageKind] = useState<"success" | "error">(
    "success",
  );
  const [metadataConfirmation, setMetadataConfirmation] = useState<{ review: MetadataReview; installCli: boolean } | null>(null);
  const [clearHistoryConfirmOpen, setClearHistoryConfirmOpen] = useState(false);
  const { fileLocations, historyError, historySettings, isDesktop, location, notes, status } = useVault();
  const locationMappings = getFileLocationMappings();

  useEffect(() => {
    if (open) {
      const preferences = loadThemePreferences();
      setThemePreferences(preferences);
      setEditingTheme(resolveThemeSlot(preferences.mode));
      setSavedThemes(loadSavedThemes());
      setInterfaceZoom(loadInterfaceZoom());
      setNoteWidth(loadNoteWidth());
      setNoteAlignment(loadNoteAlignment());
      if (isDesktop) {
        void invoke<CliStatus>("cli_status").then(setCliStatus);
        void Promise.all(SKILL_AGENTS.map(async ({ value }) => [
          value,
          await invoke<SkillInstallStatus>("cli_skill_status", { agent: value, profile: null }),
        ] as const)).then((entries) => setSkillStatuses(Object.fromEntries(entries)));
      }
    }
  }, [isDesktop, open]);

  useEffect(() => {
    if (!open || !isDesktop || !location || status !== "ready") { setMigrationReview(null); return; }
    if (cliBusy) return;
    let active = true;
    const backend = getVaultBackend();
    setMigrationReview(null);
    let pinnedPaths: string[], archivedPaths: string[];
    try { ({ pinnedPaths, archivedPaths } = getLegacyNoteFlags()); }
    catch (error) { setCliMessage(String(error)); setCliMessageKind("error"); return; }
    void invoke<MigrationPreview>("cli_migration_preview", { vaultPath: location, pinnedPaths, archivedPaths })
      .then(checkedMigrationPreview)
      .then((preview) => {
        if (active && getVaultBackend() === backend) setMigrationReview({ vaultPath: location, pinnedPaths, archivedPaths, backend, preview });
      })
      .catch((error) => {
        if (active) { setCliMessage(String(error)); setCliMessageKind("error"); }
      });
    return () => { active = false; };
  }, [cliBusy, isDesktop, location, notes, open, status]);

  // Changes apply immediately so you can preview them behind the dialog
  const update = (patch: Partial<ZerusTheme>) => {
    setThemePreferences((previous) => {
      const key = editingTheme === "light" ? "lightTheme" : "darkTheme";
      const next = {
        ...previous,
        [key]: { ...previous[key], ...patch },
      };
      saveThemePreferences(next);
      return next;
    });
  };

  const theme =
    editingTheme === "light"
      ? themePreferences.lightTheme
      : themePreferences.darkTheme;

  const setAppearanceMode = (mode: AppearanceMode) => {
    const next = { ...themePreferences, mode };
    setThemePreferences(next);
    saveThemePreferences(next);
    setEditingTheme(resolveThemeSlot(mode));
  };

  const defaultTypeKey = typeKey(defaultNoteType);
  const cleanThemeName = themeName.trim();
  const hasBuiltInName = THEME_PRESETS.some(
    (preset) =>
      preset.name.toLocaleLowerCase() === cleanThemeName.toLocaleLowerCase(),
  );
  const replacesSavedTheme = savedThemes.some(
    (saved) =>
      saved.name.toLocaleLowerCase() === cleanThemeName.toLocaleLowerCase(),
  );
  const typeOptions = defaultNoteTypeOptions(defaultNoteType, existingTypePaths);

  const reviewMetadata = async (installCli: boolean) => {
    if (!isDesktop || !location || status !== "ready" || cliBusy) return;
    const backend = getVaultBackend();
    setCliBusy(true); setCliMessage("");
    try {
      if (!backend) throw new Error("Open a vault before preparing note metadata.");
      if (!(await flushPendingWrites())) throw new Error("Save or resolve note drafts before preparing metadata.");
      if (getVaultBackend() !== backend) throw new Error("The vault changed. Review note metadata again.");
      const { pinnedPaths, archivedPaths } = getLegacyNoteFlags();
      const preview = checkedMigrationPreview(await invoke<MigrationPreview>("cli_migration_preview", { vaultPath: location, pinnedPaths, archivedPaths }));
      if (getVaultBackend() !== backend) throw new Error("The vault changed. Review note metadata again.");
      const review = { vaultPath: location, pinnedPaths, archivedPaths, backend, preview };
      setMigrationReview(review); setMetadataConfirmation({ review, installCli });
    } catch (error) { setCliMessage(String(error)); setCliMessageKind("error"); }
    finally { setCliBusy(false); }
  };

  const applyMetadata = async () => {
    const confirmation = metadataConfirmation;
    if (!confirmation || cliBusy) return;
    const { review, installCli } = confirmation;
    let metadataApplied = false;
    setCliBusy(true); setCliMessage("");
    try {
      if (getVaultBackend() !== review.backend) throw new Error("The vault changed. Review note metadata again.");
      if (!(await flushPendingWrites())) throw new Error("Save or resolve note drafts before preparing metadata.");
      if (getVaultBackend() !== review.backend) throw new Error("The vault changed. Review note metadata again.");
      const flagKey = (flags: { pinnedPaths: string[]; archivedPaths: string[] }) => JSON.stringify([[...flags.pinnedPaths].sort(), [...flags.archivedPaths].sort()]);
      if (flagKey(getLegacyNoteFlags()) !== flagKey(review)) throw new Error("Pins or archive status changed after review. Review note metadata again.");
      const result = await invoke<MigrationPreview>(installCli ? "cli_migration_apply" : "note_metadata_apply", {
        vaultPath: review.vaultPath, pinnedPaths: review.pinnedPaths, archivedPaths: review.archivedPaths,
        reviewRevision: review.preview.revision, ...(installCli ? { registerVault: true } : {}),
      });
      metadataApplied = true;
      if (getVaultBackend() === review.backend) await refreshVaultFromDisk();
      if (installCli) setCliStatus(await invoke<CliStatus>("cli_install"));
      setCliMessage(`${installCli ? "CLI installed. " : ""}Prepared ${result.notesChanged} notes: ${result.idsAdded} IDs, ${result.pinnedAdded} pins and ${result.archivedAdded} archive flags added; ${result.legacyKeysRenamed} legacy keys renamed.${getVaultBackend() !== review.backend ? ` Vault: ${review.vaultPath}.` : ""}`);
      setCliMessageKind("success");
    } catch (error) { setCliMessage(`${metadataApplied ? "Note metadata was prepared. " : ""}${String(error)}`); setCliMessageKind("error"); }
    finally { setMetadataConfirmation(null); setCliBusy(false); }
  };

  const installCli = async () => {
    if (cliBusy) return;
    setCliBusy(true); setCliMessage("");
    try {
      const status = await invoke<CliStatus>("cli_install");
      setCliStatus(status); setCliMessage(`CLI reinstalled successfully at ${status.executablePath}.`); setCliMessageKind("success");
    } catch (error) { setCliMessage(String(error)); setCliMessageKind("error"); }
    finally { setCliBusy(false); }
  };

  return (
    <>
      <Dialog open={open} onOpenChange={(next) => { if (!cliBusy) onOpenChange(next); }}>
      <DialogContent className="h-[min(660px,calc(100vh-2rem))] max-h-none max-w-2xl grid-rows-[auto_minmax(0,1fr)] overflow-hidden">
        <DialogHeader>
          <DialogTitle>Settings</DialogTitle>
          <DialogDescription>
            Choose how Zerus looks, behaves, and connects to your files.
          </DialogDescription>
        </DialogHeader>
        <Tabs defaultValue="general" className="flex min-h-0 min-w-0 flex-col">
          <TabsList className="grid w-full shrink-0 grid-cols-4">
            <TabsTrigger value="general">General</TabsTrigger>
            <TabsTrigger value="appearance">Appearance</TabsTrigger>
            <TabsTrigger value="sync">Sync</TabsTrigger>
            <TabsTrigger value="cli">CLI</TabsTrigger>
          </TabsList>

          <TabsContent value="cli" className="mt-4 min-h-0 flex-1 space-y-4 overflow-y-auto pr-1">
            {isDesktop ? (
              <>
                <div className="rounded-lg border border-border p-4">
                  <div className="flex items-start gap-3">
                    <TerminalSquare className="mt-0.5 shrink-0 text-muted-foreground" size={18} />
                    <div className="min-w-0 flex-1">
                      <p className="text-sm font-medium">Zerus command line</p>
                      <p className="mt-1 text-xs leading-relaxed text-muted-foreground">
                        Use Zerus from the command line or your AI agents. Prepare note metadata to share stable IDs, pins and archive status with the CLI and native Mac app. You can prepare notes without installing or reinstalling the CLI.
                      </p>
                      <div className="mt-3 rounded-md bg-muted/60 p-3 text-xs">
                        {migrationPreview ? (
                          <>
                            <p>{migrationPreview.notesChanged} of {migrationPreview.notesScanned} notes will be updated.</p>
                            <p className="mt-1 text-muted-foreground">
                              {migrationPreview.idsAdded} note IDs, {migrationPreview.pinnedAdded} pinned statuses, and {migrationPreview.archivedAdded} archived statuses will be added as hidden data.
                            </p>
                            {migrationPreview.blocked && (
                              <p className="mt-2 text-destructive">Some notes need review before migration: {migrationPreview.warnings.join(" · ")}</p>
                            )}
                          </>
                        ) : (
                          <p className="text-muted-foreground">{cliMessageKind === "error" && cliMessage ? "Metadata preview unavailable. Review note metadata to try again." : "Reading note metadata…"}</p>
                        )}
                      </div>
                      <div className="mt-3 flex flex-wrap gap-2">
                        <Button
                          size="sm"
                          disabled={
                            cliBusy ||
                            (!cliStatus?.installed &&
                              (!migrationPreview ||
                                migrationPreview.blocked ||
                                !location || status !== "ready"))
                          }
                          onClick={() => {
                            if (cliStatus?.installed) {
                              void installCli();
                            } else {
                              void reviewMetadata(true);
                            }
                          }}
                        >
                          {cliStatus?.updateAvailable
                            ? "Update CLI"
                            : cliStatus?.installed
                              ? "Reinstall CLI"
                              : "Install CLI"}
                        </Button>
                        <Button size="sm" variant="outline" disabled={cliBusy || !location || status !== "ready"} onClick={() => void reviewMetadata(false)}>
                          {cliBusy ? "Working…" : "Review note metadata…"}
                        </Button>
                      </div>
                      {cliStatus?.installed && (
                        <p className="mt-2 flex items-center gap-1 text-xs text-muted-foreground">
                          <CheckCircle2 size={13} className="text-green-600" /> Installed {cliStatus.installedVersion ? `v${cliStatus.installedVersion}` : "(version unknown)"} at {cliStatus.executablePath}{cliStatus.updateAvailable && ` · v${cliStatus.version} is ready to install.`}{!cliStatus.onPath && " · Add its folder to PATH to use zerus anywhere."}
                        </p>
                      )}
                    </div>
                  </div>
                </div>
                <div className="rounded-lg border border-border p-4">
                  <div className="flex items-start gap-3">
                    <Bot className="mt-0.5 shrink-0 text-muted-foreground" size={18} />
                    <div className="min-w-0 flex-1">
                      <p className="text-sm font-medium">AI agent skills</p>
                      <p className="mt-1 text-xs text-muted-foreground">Install instructions that teach an agent to use Zerus safely and consistently.</p>
                      <div className="mt-3 flex flex-wrap gap-2">
                        {SKILL_AGENTS.map(({ label, value: agent }) => (
                          <Button
                            key={agent}
                            size="sm"
                            variant="outline"
                            disabled={cliBusy}
                            onClick={async () => {
                              setCliBusy(true);
                              try {
                                const path = await invoke<string>("cli_install_skill", { agent, profile: null });
                                const status = await invoke<SkillInstallStatus>("cli_skill_status", { agent, profile: null });
                                setSkillStatuses((current) => ({ ...current, [agent]: status }));
                                setCliMessage(`${label} skill v${status.version} installed at ${path}`);
                                setCliMessageKind("success");
                              } catch (error) {
                                setCliMessage(String(error));
                                setCliMessageKind("error");
                              } finally {
                                setCliBusy(false);
                              }
                            }}
                          >
                            {skillStatuses[agent]?.updateAvailable
                              ? `Update ${label}`
                              : skillStatuses[agent]?.installed
                                ? `Reinstall ${label}`
                                : `Install for ${label}`}
                          </Button>
                        ))}
                      </div>
                      <div className="mt-5 border-t border-border pt-4">
                        <Button
                          size="sm"
                          variant="outline"
                          className="gap-1.5"
                          disabled={cliBusy}
                          onClick={async () => {
                            setCliBusy(true);
                            try {
                              const path = await saveDialog({
                                title: "Download Zerus skill",
                                defaultPath: "zerus-skill.md",
                                filters: [
                                  {
                                    name: "Markdown",
                                    extensions: ["md"],
                                  },
                                ],
                              });
                              if (!path) return;

                              setCliMessage("");
                              const savedPath = await invoke<string>(
                                "cli_export_skill",
                                { path },
                              );
                              setCliMessage(`Zerus skill saved to ${savedPath}`);
                              setCliMessageKind("success");
                            } catch (error) {
                              setCliMessage(String(error));
                              setCliMessageKind("error");
                            } finally {
                              setCliBusy(false);
                            }
                          }}
                        >
                          <Download size={13} />
                          Download skill for other agents
                        </Button>
                      </div>
                    </div>
                  </div>
                </div>
                {cliMessage && (
                  <p
                    className={`flex items-center gap-1 text-xs ${
                      cliMessageKind === "success"
                        ? "text-green-600"
                        : "text-destructive"
                    }`}
                    role="status"
                  >
                    {cliMessageKind === "success" && <CheckCircle2 size={13} />}
                    {cliMessage}
                  </p>
                )}
              </>
            ) : (
              <div className="rounded-lg border border-border p-3 text-sm">CLI installation is available in the desktop app.</div>
            )}
          </TabsContent>

          <TabsContent value="sync" className="mt-4 min-h-0 flex-1 overflow-y-auto pr-1">
            {isDesktop ? (
              <div>
              <p className="pb-2 text-xs font-semibold uppercase tracking-wider text-muted-foreground">
                File locations
              </p>
              <div className="space-y-2 rounded-lg border border-border p-3">
                <p className="text-xs text-muted-foreground">
                  Names sync with the vault. Each device maps the name to its
                  own local cloud-folder root.
                </p>
                {fileLocations.map((location) => {
                  const usages = fileLocationUsages(location.id);
                  const mapped = locationMappings[location.id];
                  return (
                    <div key={location.id} className="rounded-md border p-2">
                      <div className="flex items-center gap-2">
                        <FolderCog size={14} className="shrink-0 text-muted-foreground" />
                        <Input
                          defaultValue={location.name}
                          className="h-7 min-w-0 flex-1 text-xs"
                          aria-label="File location name"
                          onBlur={(event) =>
                            renameFileLocation(location.id, event.target.value)
                          }
                        />
                        <Button
                          variant="outline"
                          size="sm"
                          className="h-7 gap-1 text-xs"
                          onClick={() => void mapFileLocation(location.id)}
                        >
                          <MapPin size={12} /> {mapped ? "Remap" : "Map"}
                        </Button>
                        <Button
                          variant="ghost"
                          size="icon"
                          className="h-7 w-7 text-destructive hover:text-destructive"
                          disabled={usages.length > 0}
                          title={
                            usages.length
                              ? `Used by: ${usages.map(noteTitle).join(", ")}`
                              : "Remove location"
                          }
                          onClick={() => removeFileLocation(location.id)}
                        >
                          <Trash2 size={13} />
                        </Button>
                      </div>
                      <p className="mt-1 truncate pl-6 text-[11px] text-muted-foreground">
                        {mapped ?? "Not configured on this device"}
                        {usages.length > 0 && ` · ${usages.length} hub${usages.length === 1 ? "" : "s"}`}
                      </p>
                    </div>
                  );
                })}
                <div className="flex gap-2">
                  <Input
                    value={locationDraft}
                    onChange={(event) => setLocationDraft(event.target.value)}
                    placeholder="Company OneDrive"
                    className="h-8 text-xs"
                  />
                  <Button
                    size="sm"
                    className="h-8 shrink-0 gap-1 text-xs"
                    disabled={!locationDraft.trim()}
                    aria-label="Browse for the file location folder"
                    title="Browse for the local folder on this computer"
                    onClick={async () => {
                      if (await addFileLocation(locationDraft)) setLocationDraft("");
                    }}
                  >
                    <FolderOpen size={13} /> Browse folder
                  </Button>
                </div>
              </div>
              </div>
            ) : (
              <div className="rounded-lg border border-border p-3">
                <p className="text-sm font-medium">File locations</p>
                <p className="mt-1 text-xs text-muted-foreground">
                  Local folder mappings are available in the desktop app.
                </p>
              </div>
            )}
          </TabsContent>

          <TabsContent value="general" className="mt-4 min-h-0 flex-1 overflow-y-auto pr-1">
          <DateFormatSetting />
          <EditorSettings desktopTransfer vaultLocation={status === "ready" ? location : null} />
          <PropertiesPaneSettings />
          <p className="pb-2 text-xs font-semibold uppercase tracking-wider text-muted-foreground">
            Note list
          </p>
          <div className="mb-5 flex items-center justify-between gap-4 rounded-lg border border-border p-3">
            <div>
              <label
                htmlFor="hide-subtype-notes"
                className="text-sm font-medium"
              >
                Hide sub-type notes
              </label>
              <p className="mt-0.5 text-xs text-muted-foreground">
                When a type is selected, show only notes directly inside that
                folder.
              </p>
            </div>
            <Switch
              id="hide-subtype-notes"
              checked={hideSubtypeNotes}
              onCheckedChange={onHideSubtypeNotesChange}
            />
          </div>
          <p className="pb-2 text-xs font-semibold uppercase tracking-wider text-muted-foreground">
            New notes
          </p>
          <div className="mb-5 rounded-lg border border-border p-3">
            <label
              htmlFor="default-note-type"
              className="block text-sm font-medium"
            >
              Default type
            </label>
            <p className="mb-3 mt-0.5 text-xs text-muted-foreground">
              Used when you create a note from All Notes. Saved in the vault
              and shared by all devices; the folder is created when a note is
              first saved there. If you don't choose one,{" "}
              {FALLBACK_DEFAULT_FOLDER} is used.
            </p>
            <Select
              value={defaultTypeKey}
              onValueChange={(key) => {
                const next = typeOptions.find((path) => typeKey(path) === key);
                if (next) onDefaultNoteTypeChange(next);
              }}
            >
              <SelectTrigger id="default-note-type">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {typeOptions.map((path) => {
                  const key = typeKey(path);
                  return (
                    <SelectItem key={key} value={key}>
                      {key === defaultTypeKey
                        ? `${path.join(" / ")} (default)`
                        : path.join(" / ")}
                    </SelectItem>
                  );
                })}
              </SelectContent>
            </Select>
          </div>
          <p className="pb-2 text-xs font-semibold uppercase tracking-wider text-muted-foreground">
            Version history
          </p>
          <div className="mb-5 space-y-4 rounded-lg border border-border p-3">
            <div className="flex items-center justify-between gap-4">
              <div>
                <label htmlFor="history-enabled" className="text-sm font-medium">Record version history</label>
                <p className="mt-0.5 text-xs text-muted-foreground">Changes are autosaved after 5 seconds of inactivity. Turning this off preserves existing versions.</p>
              </div>
              <Switch id="history-enabled" checked={historySettings.enabled} onCheckedChange={(enabled) => void updateVersionHistorySettings({ ...historySettings, enabled })} />
            </div>
            <div className="grid grid-cols-[1fr_110px] items-end gap-3">
              <div>
                <label htmlFor="history-checkpoints" className="text-sm font-medium">Retained checkpoints</label>
                <p className="mt-0.5 text-xs text-muted-foreground">One checkpoint represents up to 3 autosaves. Kept versions are exempt.</p>
              </div>
              {historySettings.checkpointLimit === null ? (
                <Button variant="outline" size="sm" onClick={() => void updateVersionHistorySettings({ ...historySettings, checkpointLimit: 10 })}>Unlimited</Button>
              ) : (
                <Input key={historySettings.checkpointLimit} id="history-checkpoints" type="number" min={1} max={100} defaultValue={historySettings.checkpointLimit} onBlur={(event) => {
                  const checkpointLimit = Math.max(1, Math.min(100, Number(event.target.value) || 1));
                  void updateVersionHistorySettings({ ...historySettings, checkpointLimit });
                }} />
              )}
            </div>
            <div className="flex items-center justify-between gap-3">
              <Button variant="ghost" size="sm" className="px-0 text-xs text-muted-foreground" onClick={() => void updateVersionHistorySettings({ ...historySettings, checkpointLimit: historySettings.checkpointLimit === null ? 10 : null })}>{historySettings.checkpointLimit === null ? "Use a fixed limit" : "Keep unlimited checkpoints"}</Button>
              <Button variant="outline" size="sm" className="text-destructive hover:text-destructive" onClick={() => setClearHistoryConfirmOpen(true)}>Clear all history</Button>
            </div>
            {historyError && <p className="text-xs text-destructive">{historyError}</p>}
          </div>
          </TabsContent>

          <TabsContent value="appearance" className="mt-4 min-h-0 flex-1 overflow-y-auto pr-1">
          <p className="pb-2 text-xs font-semibold uppercase tracking-wider text-muted-foreground">
            Appearance
          </p>
          <div className="mb-5 rounded-lg border border-border p-3">
            <label htmlFor="appearance-mode" className="block text-sm font-medium">
              Theme
            </label>
            <p className="mb-3 mt-0.5 text-xs text-muted-foreground">
              Choose a fixed appearance or follow your system setting.
            </p>
            <Select
              value={themePreferences.mode}
              onValueChange={(value: AppearanceMode) => setAppearanceMode(value)}
            >
              <SelectTrigger id="appearance-mode">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="light">Light</SelectItem>
                <SelectItem value="dark">Dark</SelectItem>
                <SelectItem value="system">Match system</SelectItem>
              </SelectContent>
            </Select>
            <label
              htmlFor="interface-zoom"
              className="mt-4 block text-sm font-medium"
            >
              Interface zoom
            </label>
            <p className="mb-3 mt-0.5 text-xs text-muted-foreground">
              Scales text, controls, icons, and the rest of the interface.
            </p>
            <Select
              value={String(interfaceZoom)}
              onValueChange={(value) => {
                const zoom = Number(value) as InterfaceZoom;
                setInterfaceZoom(zoom);
                saveInterfaceZoom(zoom);
              }}
            >
              <SelectTrigger id="interface-zoom">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {INTERFACE_ZOOM_OPTIONS.map((zoom) => (
                  <SelectItem key={zoom} value={String(zoom)}>
                    {zoom}%{zoom === DEFAULT_INTERFACE_ZOOM ? " (Default)" : ""}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <label
              htmlFor="note-width"
              className="mt-4 block text-sm font-medium"
            >
              Note width
            </label>
            <p className="mb-3 mt-0.5 text-xs text-muted-foreground">
              Sets the width of the writing area within the editor.
            </p>
            <Select
              value={String(noteWidth)}
              onValueChange={(value) => {
                const width = Number(value) as NoteWidth;
                setNoteWidth(width);
                saveNoteWidth(width);
              }}
            >
              <SelectTrigger id="note-width">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {NOTE_WIDTH_OPTIONS.map((width) => (
                  <SelectItem key={width} value={String(width)}>
                    {width}%
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
            <label
              htmlFor="note-alignment"
              className="mt-4 block text-sm font-medium"
            >
              Alignment
            </label>
            <Select
              value={noteAlignment}
              onValueChange={(value: NoteAlignment) => {
                setNoteAlignment(value);
                saveNoteAlignment(value);
              }}
            >
              <SelectTrigger id="note-alignment" className="mt-2">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                {NOTE_ALIGNMENT_OPTIONS.map((alignment) => (
                  <SelectItem key={alignment} value={alignment}>
                    {alignment === "center" ? "Center" : "Left"}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>
          <div className="mb-4 rounded-lg border border-border p-3">
            <label htmlFor="theme-to-customize" className="block text-sm font-medium">
              Customize theme
            </label>
            <p className="mb-3 mt-0.5 text-xs text-muted-foreground">
              Pick the palette Zerus uses for each system appearance.
            </p>
            <Select
              value={editingTheme}
              onValueChange={(value: ThemeSlot) => setEditingTheme(value)}
            >
              <SelectTrigger id="theme-to-customize">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="light">Light theme</SelectItem>
                <SelectItem value="dark">Dark theme</SelectItem>
              </SelectContent>
            </Select>
          </div>
          <p className="pb-2 text-xs font-medium text-muted-foreground">
            Presets for the {editingTheme} theme
          </p>
          <div className="flex flex-wrap gap-2 pb-4">
            {THEME_PRESETS.map((preset) => (
              <button
                type="button"
                key={preset.name}
                onClick={() => update(preset.theme)}
                className="flex items-center gap-1.5 rounded-full border border-border px-2.5 py-1 text-xs transition-colors hover:bg-muted"
              >
                <span className="flex overflow-hidden rounded-full border border-black/10">
                  {[
                    preset.theme.sidebarBg,
                    preset.theme.surface,
                    preset.theme.accent,
                  ].map((color) => (
                    <span
                      key={color}
                      className="h-3 w-3"
                      style={{ backgroundColor: color }}
                    />
                  ))}
                </span>
                {preset.name}
              </button>
            ))}
          </div>
          {savedThemes.length > 0 && (
            <div className="pb-4">
              <p className="pb-2 text-xs font-medium text-muted-foreground">
                Saved themes
              </p>
              <div className="flex flex-wrap gap-2">
                {savedThemes.map((saved) => (
                  <div
                    key={saved.name}
                    className="flex items-center overflow-hidden rounded-full border border-border"
                  >
                    <button
                      type="button"
                      onClick={() => update(saved.theme)}
                      className="flex items-center gap-1.5 py-1 pl-2.5 pr-2 text-xs transition-colors hover:bg-muted"
                    >
                      <span className="flex overflow-hidden rounded-full border border-black/10">
                        {[
                          saved.theme.sidebarBg,
                          saved.theme.surface,
                          saved.theme.accent,
                        ].map((color) => (
                          <span
                            key={color}
                            className="h-3 w-3"
                            style={{ backgroundColor: color }}
                          />
                        ))}
                      </span>
                      {saved.name}
                    </button>
                    <button
                      type="button"
                      aria-label={`Delete saved theme ${saved.name}`}
                      title={`Delete ${saved.name}`}
                      onClick={() =>
                        setSavedThemes(deleteSavedTheme(saved.name))
                      }
                      className="border-l border-border px-2 py-1.5 text-muted-foreground transition-colors hover:bg-muted hover:text-destructive"
                    >
                      <Trash2 size={12} />
                    </button>
                  </div>
                ))}
              </div>
            </div>
          )}
          <div className="space-y-1">
            {THEME_TOKENS.map((token) => (
              <div
                key={token.key}
                className="flex items-center gap-3 rounded-md px-1 py-1.5"
              >
                <label
                  htmlFor={`theme-${token.key}`}
                  className="min-w-0 flex-1"
                >
                  <span className="block text-sm">{token.label}</span>
                  <span className="block truncate text-xs text-muted-foreground">
                    {token.hint}
                  </span>
                </label>
                <HexInput
                  value={theme[token.key]}
                  onCommit={(hex) => update({ [token.key]: hex })}
                />
                <input
                  id={`theme-${token.key}`}
                  type="color"
                  value={theme[token.key]}
                  onChange={(event) =>
                    update({ [token.key]: event.target.value })
                  }
                  className="h-7 w-9 shrink-0 cursor-pointer rounded border border-border bg-transparent p-0.5"
                />
              </div>
            ))}
          </div>
          <div className="mt-3 rounded-md border border-border p-3">
            <label htmlFor="theme-name" className="text-sm font-medium">
              Save these colours as a theme
            </label>
            <p className="mb-2 mt-0.5 text-xs text-muted-foreground">
              Your saved theme will appear above with the built-in presets.
            </p>
            <div className="flex gap-2">
              <Input
                id="theme-name"
                value={themeName}
                maxLength={MAX_SAVED_THEME_NAME_LENGTH}
                onChange={(event) => setThemeName(event.target.value)}
                placeholder="Theme name"
                className="h-8 text-xs"
                onKeyDown={(event) => {
                  if (
                    event.key === "Enter" &&
                    cleanThemeName &&
                    !hasBuiltInName
                  ) {
                    setSavedThemes(saveNamedTheme(cleanThemeName, theme));
                  }
                }}
              />
              <Button
                type="button"
                size="sm"
                className="h-8 shrink-0 gap-1.5 text-xs"
                disabled={!cleanThemeName || hasBuiltInName}
                onClick={() =>
                  setSavedThemes(saveNamedTheme(cleanThemeName, theme))
                }
              >
                <Save size={13} />
                {replacesSavedTheme ? "Update theme" : "Save theme"}
              </Button>
            </div>
            {hasBuiltInName && (
              <p className="mt-1.5 text-xs text-destructive">
                Choose a name that is different from a built-in theme.
              </p>
            )}
          </div>
          <div className="flex justify-end pt-3">
            <Button
              variant="outline"
              size="sm"
              className="gap-1.5"
              onClick={() => {
                const preferences = {
                  mode: "system" as const,
                  lightTheme: { ...DEFAULT_LIGHT_THEME },
                  darkTheme: { ...DEFAULT_DARK_THEME },
                };
                setThemePreferences(preferences);
                saveThemePreferences(preferences);
                setEditingTheme(resolveThemeSlot(preferences.mode));
                setInterfaceZoom(DEFAULT_INTERFACE_ZOOM);
                saveInterfaceZoom(DEFAULT_INTERFACE_ZOOM);
                setNoteWidth(DEFAULT_NOTE_WIDTH);
                saveNoteWidth(DEFAULT_NOTE_WIDTH);
                setNoteAlignment(DEFAULT_NOTE_ALIGNMENT);
                saveNoteAlignment(DEFAULT_NOTE_ALIGNMENT);
                onHideSubtypeNotesChange(false);
              }}
            >
              <RotateCcw size={13} /> Reset to defaults
            </Button>
          </div>
          </TabsContent>
        </Tabs>
        </DialogContent>
      </Dialog>
      <AlertDialog open={metadataConfirmation !== null} onOpenChange={(next) => { if (!next && !cliBusy) setMetadataConfirmation(null); }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>{metadataConfirmation?.installCli ? "Install the CLI and prepare notes?" : "Prepare shared note metadata?"}</AlertDialogTitle>
            <AlertDialogDescription>
              {metadataConfirmation?.review.preview.notesChanged ?? 0} notes will receive hidden metadata:
              {" "}{metadataConfirmation?.review.preview.idsAdded ?? 0} IDs,
              {" "}{metadataConfirmation?.review.preview.pinnedAdded ?? 0} pins and
              {" "}{metadataConfirmation?.review.preview.archivedAdded ?? 0} archive flags.
              {(metadataConfirmation?.review.preview.legacyKeysRenamed ?? 0) > 0 && ` ${metadataConfirmation?.review.preview.legacyKeysRenamed} legacy metadata keys will be renamed.`}
              {!metadataConfirmation?.installCli && " The CLI installation, vault registration and vault settings will stay unchanged."}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <p className="break-all text-xs text-muted-foreground">{metadataConfirmation?.review.vaultPath}</p>
          <pre className="max-h-40 overflow-auto whitespace-pre-wrap break-all rounded-md bg-muted p-3 text-xs">{metadataConfirmation?.review.preview.changedPaths.join("\n") || "Note metadata is already up to date."}</pre>
          {metadataConfirmation?.review.preview.blocked && <p className="text-sm text-destructive">{metadataConfirmation.review.preview.warnings.join(" · ")}</p>}
          <AlertDialogFooter>
            <AlertDialogCancel disabled={cliBusy}>Cancel</AlertDialogCancel>
            <AlertDialogAction disabled={cliBusy || status !== "ready" || metadataConfirmation?.review.preview.blocked || (!metadataConfirmation?.installCli && metadataConfirmation?.review.preview.notesChanged === 0)} onClick={(event) => { event.preventDefault(); void applyMetadata(); }}>
              {cliBusy ? "Working…" : metadataConfirmation?.installCli ? "Install CLI" : "Prepare notes"}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
      <AlertDialog open={clearHistoryConfirmOpen} onOpenChange={setClearHistoryConfirmOpen}>
        <AlertDialogContent>
          <AlertDialogHeader><AlertDialogTitle>Clear all version history?</AlertDialogTitle><AlertDialogDescription>This permanently deletes automatic and kept versions for every note in this vault. Current notes and live images are not changed.</AlertDialogDescription></AlertDialogHeader>
          <AlertDialogFooter><AlertDialogCancel>Cancel</AlertDialogCancel><AlertDialogAction className="bg-destructive text-destructive-foreground" onClick={() => void clearVaultVersionHistory().then(() => setClearHistoryConfirmOpen(false))}>Clear all history</AlertDialogAction></AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </>
  );
}
