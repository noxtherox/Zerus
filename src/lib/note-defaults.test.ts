import { describe, expect, it } from "vitest";
import {
  defaultNoteTypeAfterRename,
  defaultNoteTypeOptions,
  deletingTypeRemovesDefault,
  isValidDefaultFolder,
  parseDefaultFolder,
  resolveDefaultNoteType,
  shouldMigrateLegacyDefault,
  updateNoteDefaultsText,
} from "./note-defaults";

describe("default folder validation", () => {
  it("accepts vault-relative folder paths of 1 to 8 segments", () => {
    expect(isValidDefaultFolder("Notes")).toBe(true);
    expect(isValidDefaultFolder("Work/Client Projects")).toBe(true);
    expect(isValidDefaultFolder("a/b/c/d/e/f/g/h")).toBe(true);
    expect(isValidDefaultFolder("Café")).toBe(true);
  });

  it("rejects malformed, hidden, attachment and oversized paths", () => {
    for (const invalid of [
      "",
      "/Notes",
      "Notes/",
      "Work//Projects",
      ".zerus",
      "Work/.hidden",
      "Work\\Projects",
      "C:",
      "Line\nBreak",
      "Tab\there",
      "assets",
      "assets/images",
      "a/b/c/d/e/f/g/h/i",
      "é".repeat(51),
      42,
      null,
      ["Notes"],
    ]) {
      expect(isValidDefaultFolder(invalid)).toBe(false);
    }
    expect(isValidDefaultFolder("x".repeat(100))).toBe(true);
    expect(isValidDefaultFolder("Assets")).toBe(true);
  });
});

describe("note defaults file", () => {
  it("treats a missing, unparseable or invalid file as absent", () => {
    expect(parseDefaultFolder(null)).toBeNull();
    expect(parseDefaultFolder("not json")).toBeNull();
    expect(parseDefaultFolder("[\"Notes\"]")).toBeNull();
    expect(parseDefaultFolder('{"version":1}')).toBeNull();
    expect(parseDefaultFolder('{"version":1,"defaultFolder":"assets"}')).toBeNull();
    expect(parseDefaultFolder('{"version":1,"defaultFolder":["Notes"]}')).toBeNull();
    expect(parseDefaultFolder('{"version":1,"defaultFolder":"Work/Projects"}')).toEqual([
      "Work",
      "Projects",
    ]);
  });

  it("writes sorted JSON and preserves unknown keys", () => {
    const text = updateNoteDefaultsText(
      '{"zeta":{"b":2,"a":1},"alpha":true,"version":1,"defaultFolder":"Old"}',
      ["Notes"],
    );
    expect(text).toBe(
      `${JSON.stringify(
        { alpha: true, defaultFolder: "Notes", version: 1, zeta: { a: 1, b: 2 } },
        null,
        2,
      )}\n`,
    );
    expect(Object.keys(JSON.parse(text!))).toEqual([
      "alpha",
      "defaultFolder",
      "version",
      "zeta",
    ]);
  });

  it("creates the file from nothing and removes only the default on reset", () => {
    expect(JSON.parse(updateNoteDefaultsText(null, ["Work", "Inbox"])!)).toEqual({
      defaultFolder: "Work/Inbox",
      version: 1,
    });
    expect(
      JSON.parse(updateNoteDefaultsText('{"version":1,"defaultFolder":"Work","other":1}', null)!),
    ).toEqual({ other: 1, version: 1 });
  });

  it("skips writes that would not change anything and refuses invalid folders", () => {
    expect(updateNoteDefaultsText(null, null)).toBeNull();
    expect(updateNoteDefaultsText('{"version":1}', null)).toBeNull();
    expect(updateNoteDefaultsText('{"defaultFolder":"Notes","version":1}', ["Notes"])).toBeNull();
    expect(() => updateNoteDefaultsText(null, ["assets"])).toThrow();
  });
});

describe("effective default type", () => {
  it("prefers the vault value over every other source", () => {
    expect(
      resolveDefaultNoteType({
        vaultFolder: ["Work"],
        legacyFolder: ["Device"],
        topLevelTypes: ["inbox"],
      }),
    ).toEqual(["Work"]);
  });

  it("uses this device's legacy value when the vault has none", () => {
    expect(
      resolveDefaultNoteType({
        vaultFolder: null,
        legacyFolder: ["Device", "Sub"],
        topLevelTypes: ["inbox"],
      }),
    ).toEqual(["Device", "Sub"]);
  });

  it("keeps an existing Inbox folder in its real spelling", () => {
    expect(
      resolveDefaultNoteType({
        vaultFolder: null,
        legacyFolder: null,
        topLevelTypes: ["Work", "INBOX"],
      }),
    ).toEqual(["INBOX"]);
  });

  it("falls back to Notes, ignoring invalid sources", () => {
    expect(
      resolveDefaultNoteType({
        vaultFolder: ["assets"],
        legacyFolder: [".hidden"],
        topLevelTypes: ["Work", "Work/inbox"],
      }),
    ).toEqual(["Notes"]);
  });

  it("migrates only a valid legacy value when the vault has no value", () => {
    expect(shouldMigrateLegacyDefault(null, ["Device"])).toBe(true);
    expect(shouldMigrateLegacyDefault(["Work"], ["Device"])).toBe(false);
    expect(shouldMigrateLegacyDefault(null, null)).toBe(false);
    expect(shouldMigrateLegacyDefault(null, ["assets"])).toBe(false);
  });
});

describe("default type maintenance", () => {
  it("remaps the default when it or an ancestor is renamed", () => {
    expect(defaultNoteTypeAfterRename(["Work"], ["Work"], ["Jobs"])).toEqual(["Jobs"]);
    expect(
      defaultNoteTypeAfterRename(["Work", "Inbox"], ["Work"], ["Archive", "Work"]),
    ).toEqual(["Archive", "Work", "Inbox"]);
    expect(defaultNoteTypeAfterRename(["Workshop"], ["Work"], ["Jobs"])).toBeNull();
    expect(defaultNoteTypeAfterRename(["Notes"], ["Work"], ["Jobs"])).toBeNull();
  });

  it("falls back only when the default or an ancestor is deleted", () => {
    expect(deletingTypeRemovesDefault(["Work", "Inbox"], ["Work"])).toBe(true);
    expect(deletingTypeRemovesDefault(["Work"], ["Work"])).toBe(true);
    expect(deletingTypeRemovesDefault(["Workshop"], ["Work"])).toBe(false);
    expect(deletingTypeRemovesDefault(["Work"], ["Work", "Inbox"])).toBe(false);
  });

  it("offers the current default first and only valid folders", () => {
    expect(
      defaultNoteTypeOptions(["Notes"], [["Work"], ["assets"], ["Notes"], ["Work", "Sub"]]),
    ).toEqual([["Notes"], ["Work"], ["Work", "Sub"]]);
  });
});
