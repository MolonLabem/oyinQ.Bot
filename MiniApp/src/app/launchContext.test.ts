import { describe, expect, it } from "vitest";
import { miniAppLaunchContext } from "./launchContext";

describe("Mini App launch context", () => {
  it("opens setup for the exact signed group ID and rejects malformed IDs", () => {
    expect(miniAppLaunchContext("?community=other", "setup-1001234567890")).toEqual({ setupChatId: -1001234567890 });
    for (const invalid of ["setup123", "setup-0", "setup-999999999999999999", "setup-100123abc"])
      expect(miniAppLaunchContext("", invalid).setupChatId).toBeUndefined();
  });
  it("returns to participant screens even when Telegram retains the original setup parameter", () => {
    expect(miniAppLaunchContext("?participant=1&tab=profile&community=club", "setup-1001234567890"))
      .toEqual({ communityKey: "club", gatheringId: undefined });
  });
  it("resolves group vote details and the organizer's private slot link", () => {
    const id = "1b67be1d-caba-41d0-855d-04bc29bd042d";
    const group = "w-Hb5nG7rK0EGFXQS8Kb0ELQ-club";
    expect(miniAppLaunchContext("", group)).toEqual({ communityKey: "club", proposalId: id });
    expect(miniAppLaunchContext("?community=club&proposal=" + id + "&slot=0"))
      .toEqual({ communityKey: "club", proposalId: id, proposalSlot: 0 });
    expect(miniAppLaunchContext("?community=other", group).proposalId).toBeUndefined();
  });
  it("opens a gathering from the direct Main Mini App start parameter", () => {
    expect(miniAppLaunchContext("", "g-Hb5nG7rK0EGFXQS8Kb0ELQ-club-main")).toEqual({
      communityKey: "club-main",
      gatheringId: "1b67be1d-caba-41d0-855d-04bc29bd042d"
    });
  });

  it("continues to accept community-only start parameters", () => {
    expect(miniAppLaunchContext("", "community-club-main")).toEqual({
      communityKey: "club-main",
      gatheringId: undefined
    });
  });

  it("prefers explicit Mini App URL query parameters", () => {
    expect(miniAppLaunchContext("?community=camp&gathering=query-id", "g-Hb5nG7rK0EGFXQS8Kb0ELQ-club-main"))
      .toEqual({ communityKey: "camp", gatheringId: "query-id" });
  });

  it("ignores malformed gathering start parameters", () => {
    expect(miniAppLaunchContext("", "g-invalid-club")).toEqual({
      communityKey: undefined,
      gatheringId: undefined
    });
  });
});

it("opens a shared collection independently of the stored community context", () => {
  const id = "1b67be1d-caba-41d0-855d-04bc29bd042d";
  expect(miniAppLaunchContext("?community=camp", "shared-profile-" + id)).toEqual({ sharedProfileId: id });
  expect(miniAppLaunchContext("", "shared-profile-bad/id").sharedProfileId).toBeUndefined();
});
