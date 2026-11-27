# OyinQ product review

27/11/2026 · Based on the repository at `f878916` and the current local changes. The slash-command incident includes a direct user confirmation. The product conclusions come from the implemented workflows. No production usage or conversion figures were available for this review.

## What people can do today

| Moment | Player or organizer experience |
| --- | --- |
| Find a game | Search a club catalog or personal collection, filter by player count, complexity and duration, inspect supported expansions, and see gatherings for the game. Wishlists show community demand, including games with interested players and no upcoming gathering. Saved game details remain available during a BGG outage. |
| Get a table together | An organizer can create a gathering or repeat a previous one with a new date. Players see seats, guests, waitlist position and potential time conflicts. Telegram announces gatherings and delivers reminders. An organizer can request a shared recruitment message when tables need people. |
| Coordinate a camp | Register for exact attendance days, select accommodation, answer organizer questions and review the price breakdown. Players can distinguish boxes they could bring from ones they have promised, restrict dates, respond to requests and control profile visibility. Admins can filter and export the roster. |
| Keep a personal record | One collection follows the player across communities. A personal calendar spans authorized communities and downloads as an ICS snapshot. After a gathering, an organizer or authorized admin can confirm whether it happened, correct the actual roster and record the play. Players can take a confirmed play into BG Stats. |
| Run a community | Admins manage a scoped club or camp, shared collections, recruitment settings, announcements, posting topics and exports. Their dashboard identifies gatherings that need attention, including unconfirmed boxes and publication problems. |

Two additions are implemented in the **local working tree**. A Telegram group owner or admin can initialize an observed group and become its first OyinQ admin. A club admin can copy a verified member’s saved collection into an editable club catalog. The copy is a one-time merge. Separately, the production webhook was restored and a player confirmed that a private `/menu` reply arrived.

## Where to invest

### 1. Detect a silent Telegram bot

The outage exposed a specific blind spot. The public health endpoint returned success while Telegram had no webhook registered. The existing admin dashboard can diagnose problems with individual announcements, but a missing webhook prevents incoming commands across communities.

Add a periodic read-only check in webhook mode. Compare the registered address with the configured address in memory, report a redacted match or mismatch, and track recent delivery errors and backlog growth. Send the operator alert through a channel independent of this bot. Keep the web-server liveness probe separate so a Telegram incident does not restart healthy instances.

**Effort and proof.** Small to medium, depending on the alert destination. In an isolated integration test, simulate a missing webhook, a wrong destination and a growing queue. The operator should be alerted within two check intervals and receive a recovery signal after service resumes. This gives a measurable result even before enough clubs exist for a usage study. [Application health endpoint](../Program.cs) · [Webhook setup](../Integrations/Telegram/TelegramWebhookSetupService.cs) · [Telegram webhook status fields](https://core.telegram.org/bots/api#webhookinfo)

### 2. Take a new admin straight to their first gathering

Self-service setup ends with a configured group and a welcome message. The admin still has to discover where to publish the first playable table. For a club, show **«Создать первый сбор»** on the setup result, with **«Добавить игры»** as an optional action. For a camp, take the organizer to the next unmet prerequisite for activation, then to the existing registration or gathering flow. Derive the prompt from the community’s current state so it disappears when it has served its purpose.

**Effort and proof.** Small to medium because the destinations and most state already exist. Ask a first-time organizer to connect a test group and get a second person into a gathering without help. After release, track the share of newly initialized clubs with a second player signed up within seven days. Measure camps separately because their opening date affects that interval. [Group welcome](../Integrations/Telegram/TelegramEntryText.cs) · [Administration](../MiniApp/src/pages/admin/AdminPage.tsx)

### 3. Let a host propose times for a wanted game

OyinQ can already say “people want this game” and “there are no upcoming tables.” Today a host must choose a start time before finding out whether those players can attend. A wishlist cannot answer whether four people can play on Friday evening.

Pilot **«Предложить время»** on the club demand list. A host proposes two or three slots for one game. Members mark every slot that works. Show counts, let the host choose a slot, then open the regular gathering form with the game and time filled in. A vote is availability only. The published gathering still has explicit signup, capacity and conflict checks.

**Effort and proof.** Medium to large because a proposal needs an owner, an expiry and a handoff to a single gathering. First try the same process manually with a club that already uses its wishlist. Compare how often proposed games reach minimum attendance with the club’s current way of choosing a date. Advance to a built pilot if hosts reuse it or it produces tables that otherwise stalled. [Community demand](../MiniApp/src/pages/games/CommunityDemand.tsx) · [Existing creation and conflict rules](connected-planning.md)

### 4. Give camp players a packing list

The profile already filters to **«Точно привезу»**. The additional job is physical: a player packing on Thursday needs to know which base games and expansions still have to go into the bag, and which are needed on arrival day. Public box promises should keep their existing meaning when someone ticks off a packed item.

Open a personal **«Что взять»** view from the existing filter. Group promised items by their first applicable attendance day, keep expansions beside the base game where possible, and offer a private **«Упаковано»** check. Start with the player's own list. Venue inventory and check-in can wait until organizers demonstrate a separate need.

**Effort and proof.** Medium. The read path can reuse commitments and attendance dates. A persistent private mark needs a small addition and sensible handling when dates or commitments change. Pilot with one camp. Ask players to pack from the list and record whether organizers still have to chase promised boxes on arrival. [Collection filters and expansion handling](profile-collection.md) · [Commitments and dates](camp-wishlist.md)

## Decision

Implementation update, 27/11/2026. The owner chose a private Telegram DM for incident and recovery alerts. It can reach the operator during an inbound webhook failure. If Telegram’s outbound Bot API is unavailable, the incident is recorded in the service logs. First-gathering guidance and club wishlist time proposals have also been implemented locally. [Monitor behavior and configuration](telegram-webhook-monitoring.md)

Schedule the Telegram check first because a single failure interrupts every community. Ship the first-gathering handoff alongside the self-service rollout. Use the next club game night to test time proposals and the next camp to test the packing list. Those two trials will show which larger feature deserves development time.
