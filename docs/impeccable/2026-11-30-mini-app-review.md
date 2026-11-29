# OyinQ Mini App review

Impeccable reviewed the release baseline `09a0df1` on 30/11/2026. The design review and detector ran in separate agent contexts. This is an Operate interface for Russian-speaking players, table organizers, and community administrators.

## Critique

The game, start time, and open seats give gathering cards a clear reading order. Shared game cards, list density controls, calendar keyboard navigation, and draft recovery are worth preserving. Newcomers have to recognize a bare plus or remember the bot’s commands. Camp organizers see enough information to start a gathering before learning who will bring its box. The BGG review describes adding games even when confirmation also removes past imports.

| Nielsen heuristic | Score | Review finding |
| --- | ---: | --- |
| System status | 3 | The admin Telegram picker leaves the next step implicit after fallback. |
| Match with the real world | 3 | Game and attendance terms are familiar. Delivery mechanics take over some labels. |
| Control and freedom | 3 | Drafts and dialogs generally support leaving and resuming. |
| Consistency | 3 | Shared controls work across screens. Bot help cites older navigation paths. |
| Error prevention | 3 | Attendance and destructive checks are strong. Import reconciliation needs more context before confirmation. |
| Recognition | 2 | A bare plus and a chat-only admin entry hide frequent actions. |
| Efficiency | 3 | Experienced players have filters, density controls, bulk collection actions, and calendar export. |
| Minimalism | 3 | Gathering cards scan well. Camp wishes put several layers of equally weighted controls above the games. |
| Recovery | 3 | Most screens offer useful retry. The Telegram picker leaves users waiting in the wrong place. |
| Help | 2 | Task help is in the bot and has drifted from the current Mini App. |
| **Total** | **28/40** | **Good** |

The first-time player can identify a game and available seats but may miss how to start a table. The Camp attendee needs to see the box and attendance implications before committing. The organizer needs to find management inside the app and know when Telegram opens a separate step. The collector needs to distinguish selected items from ownership reconciliation before confirming an import.

Coverage included the community picker, Telegram launch and unavailable states, global and shared profiles, Club and Camp gathering lists, calendar, details, create and edit, catalog and filters, wishlist and linked polls, personal collection and import, Camp registration, profile settings and deletion, administration directory and setup, collection, roster, permissions, notifications, publishing, export, and public privacy. The detector scanned 87 source files and seven rendered route/theme combinations, with zero primary hits and three distinct visual advisories. The browser review confirmed awkward line breaks in the narrow roster and Camp registration. The baseline used fictional API data.

## Improvement prompts

1. **`$impeccable onboard` and `$impeccable clarify`**. Start in the Mini App. Give authorized admins a visible route from the community picker and profile settings, with a visible route back to the participant experience. Offer brief, optional task help inside the Mini App. Give a newly connected group a single contextual «Открыть OyinQ» button and route ordinary bot entry to the shared Mini App. Keep contextual links and the existing commands working.
2. **`$impeccable harden`**. When the native peer picker cannot open and the bot has sent its fallback, tell an admin where to look, what to choose, and where to return. Test native success and the fallback without changing ticket ownership, authorization, or retry semantics.
3. **`$impeccable layout` and `$impeccable clarify`**. Give «Создать сбор» a visible text label. In Camp creation, show box availability and the user's existing controls in the main form and keep expansion selection separate. Clarify the personal calendar scope and call the poll action «Создать голосование», with Telegram delivery explained nearby.
4. **`$impeccable clarify` and `$impeccable harden`**. Explain what personal BGG confirmation adds and may remove before the choices and beside the confirmation. Use ownership reconciliation evidence and report applied effects when the server provides them. Preserve saved imports, retry safety, manual records, and current Camp commitments.
5. **`$impeccable distill` and `$impeccable polish`**. Keep Camp wish search, filtering and adding in the main path. Reduce competition from list utilities. Use compact, readable labels in the roster. Shorten the Camp registration disclosure and keep related price phrases together. Give organizers a searchable city and seasonal UTC offset in the shared timezone control. Direct visitors from the public privacy page back to Telegram. Verify both themes, keyboard access, narrow widths, expanded dialogs, and real Cyrillic labels.

Questions skipped: the user set a Mini App-first direction and authorized execution of the improvement prompts.
