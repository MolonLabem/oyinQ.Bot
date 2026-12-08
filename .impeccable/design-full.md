---
name: "OyinQ"
description: "The visual system for OyinQ’s Russian-language Telegram Mini App."
colors:
  primary: "#2878c8"
  button-text: "#fff"
  bg: "#f4f6f8"
  surface: "#fff"
  text: "#17202a"
  success: "#287a50"
  attention: "#8a6500"
  danger: "#c63e3e"
  interest: "#6d50aa"
  club: "#3f82c5"
  camp: "#b45f43"
typography:
  page:
    fontFamily: "Inter, ui-sans-serif, system-ui, -apple-system, BlinkMacSystemFont, \"Segoe UI\", sans-serif"
    fontSize: "clamp(1.55rem, 1.25rem + 1.5vw, 2rem)"
    fontWeight: 700
    letterSpacing: "-.025em"
  section:
    fontSize: "1.05rem"
    fontWeight: 700
  title:
    fontSize: ".9375rem"
    fontWeight: 650
    lineHeight: 1.35
  body:
    fontFamily: "Inter, ui-sans-serif, system-ui, -apple-system, BlinkMacSystemFont, \"Segoe UI\", sans-serif"
    fontSize: "1rem"
    fontWeight: 400
  small:
    fontSize: ".875rem"
  caption:
    fontSize: ".8125rem"
  label:
    fontSize: ".75rem"
rounded:
  small: "8px"
  control: "12px"
  reading-card: "14px"
  card: "18px"
  pill: "999px"
spacing:
  space-1: ".25rem"
  space-2: ".5rem"
  space-3: ".75rem"
  space-4: "1rem"
  space-5: "1.5rem"
  space-6: "2rem"
components:
  button-primary:
    backgroundColor: "{colors.primary}"
    textColor: "{colors.button-text}"
    rounded: "{rounded.control}"
    padding: ".625em 1em"
  button-secondary:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.text}"
    rounded: "{rounded.control}"
    padding: ".625em 1em"
  button-ghost:
    rounded: "{rounded.control}"
    padding: ".625em 1em"
  button-danger:
    rounded: "{rounded.control}"
    padding: ".625em 1em"
  field:
    rounded: "{rounded.control}"
    padding: ".625em .75em"
  badge:
    rounded: "{rounded.pill}"
    padding: "{spacing.space-1} {spacing.space-2}"
    typography: "{typography.label}"
  card:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.text}"
    rounded: "{rounded.card}"
  bottom-nav:
    typography: "{typography.label}"
  game-card:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.text}"
    rounded: "{rounded.reading-card}"
    padding: "1rem"
---

# OyinQ Design System

## Overview

**Creative North Star: "The club noticeboard"**

A player opening Telegram should be able to spot the game, the start time and the available seats in a glance. Russian labels and familiar controls carry the action. Game covers and community photos give each table and group its identity.

- A persistent community context above the content and labeled destinations below it.
- Game facts in the same positions across catalog, wishlist and gathering cards.
- Short forms and readable lists that fit a narrow Telegram WebView.

## Colors

Telegram supplies the page, surface, text, link and button colors at runtime. The frontmatter records the light fallbacks. The dark theme supplies its own page, surface and semantic colors in `MiniApp/src/app/styles.css`. A filled action has a separate dark fallback from link text. Muted text, separators and status backgrounds are mixed from the active theme.

Blue identifies actions and links. Club blue and camp terracotta identify the selected community. Green confirms, ochre calls for attention, red marks an error or destructive action, and violet identifies interest. The BGG difficulty badge has its own five-step palette and a text label.

**Community identity.** Use the club or camp accent beside the community’s name. Reserve confirmation, attention and error colors for the state of the action or game.

## Typography

Use the established Inter and system sans-serif stack for headings, forms, facts and navigation. Input text inherits the surrounding type. The page heading scales with the viewport. A section title groups related controls. On a game card, the semibold title wraps alongside the difficulty label and the player count and duration sit below it. Small labels carry short facts. Instructions and explanations use body or small text.

## Layout

A sticky community selector and fixed bottom navigation frame a scrolling column. Both join the document flow when the available vertical space is very short or the keyboard overlays it. Account for the host’s safe areas above, below and at the edges. Detail pages, gathering forms and profiles center on a 51.25rem reading column. Wider admin lists can use more of the 87.5rem shell. At narrow widths cards tighten their padding and action rows wrap. A wide screen adds space and can reveal extra roster columns.

The spacing scale steps from .25rem to 2rem. Standard buttons and fields have a 2.875rem minimum height and a 44 CSS-pixel target floor. Small navigation, dialog and icon actions commonly keep a 44 CSS-pixel target. Keep focus and list position when returning from game details.

## Elevation & Depth

Surface color and a fine full border distinguish most sections. The base card allows a soft shadow. Game cards and the main profile, form and detail views use flat panels. Floating elements can use a deeper shadow. The active bottom destination uses an inset shadow and a slight downward shift. Respect the reduced-motion preference for transitions.

## Shapes

Game covers have modest rounded corners. Form fields and buttons share a larger radius. Base cards have the broadest corners, with a tighter radius on game and reading cards. Reserve the pill shape for short badges. Keep a focused control’s outline visible next to the surrounding border.

## Components

- **Mobile list density.** Keep search, view and filters within reach above results. Preserve the chosen view as page size changes. At larger page sizes reduce cover size, padding and secondary metadata before reducing the space available for titles or touch targets. Show collection management actions when the participant enters selection mode.
- **Catalog and wishlist views.** Put the native view selector beside search. Detailed cards show the full metadata. Compact rows lead with the title and a small cover. The grid leads with box art and fits two columns on a narrow phone. Keep game titles readable, Camp commitments editable in place and expanded voting forms as wide as the list.
- **Actions and fields.** A filled button marks the principal action. A neutral button handles alternatives such as member search. Tinted link and destructive buttons carry their own text and border colors. Inputs sit under visible labels, with hints or errors adjacent. Focus gets a 3px outline with a 2px offset on standard fields and buttons.
- **Game cards.** The shared card places the cover at the leading edge and the difficulty badge near the upper right. Player count and duration occupy the same positions in different contexts. An absent cover gets a die placeholder. Gathering cards use occupied seats in the player slot.
- **Navigation.** Player navigation pairs icons with «Сборы», «Игры» and «Профиль». Administration supplies its own destinations using the same bar. Use page tabs for subsections and segmented controls for a short set of filters.
- **Community administration.** Keep the selected community in the header. The bottom bar contains «Обзор», «Сборы» and «Уведомления». The overview gives the next setup action and contextual links to the Club collection or Camp roster. Place global actions in the community directory.
- **Mini App entry and handoffs.** The community picker and profile settings link authorized users to management. Place «К приложению» after the admin page content, above the bottom navigation when present. Give group setup the first section of the community directory and keep all-community actions together below it. If Telegram sends a fallback picker to the bot chat, show the destination and next action in the form.
- **Review before confirming.** Use an icon-only button with an accessible name for creating or resuming a gathering in the toolbar. Use a labeled action in the empty schedule. Show the Camp box next to date and time. In personal BGG reviews, show which previously imported games can be removed and report the applied counts after saving.
- **Voting for a time.** Reuse the gathering calendar and 24-hour controls. Put the count and minimum beside each proposed time. The creation form shows how many people chose the selected time and lets the organizer confirm the gathering.
- **Notices.** Use a full border and a tinted surface. Success, warning and error variants keep the same geometry. The message names the outcome and gives a recovery action when one exists.

## Do's and Don'ts

- Do show seat counts, commitment and difficulty in words or numbers alongside their color cues.
- Do reuse the game card and its missing-cover fallback across browse and selection flows.
- Do keep the active community visible and honor Telegram’s content safe areas.
- Do put routine actions in the Mini App and explain any Telegram handoff at the point of use.
- Don’t give an informational notice the appearance of a primary action.
- Don’t shrink interactive controls to make a long Russian title fit. Let the title and facts wrap.
- Don’t add decorative depth inside a reading card or nested form.
