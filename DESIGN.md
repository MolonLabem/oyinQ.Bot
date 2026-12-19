---
name: "OiynQ"
description: "The visual system for OiynQ’s Russian-language Telegram Mini App."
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
    padding: "{spacing.space-4}"
---

# OiynQ Design System

<!-- impeccable:design-map -->
Name: OiynQ
Colors: primary: primary #2878c8; secondary: success #287a50; neutral: button-text #fff; secondary: attention #8a6500; secondary: danger #c63e3e; secondary: interest #6d50aa; secondary: club #3f82c5 (+4 more in the sidecar)
Fonts: Inter (page, body)
Spacing: space-1 .25rem, space-2 .5rem, space-3 .75rem, space-4 1rem, space-5 1.5rem, space-6 2rem
Radius: small 8px, control 12px, reading-card 14px, card 18px, pill 999px
North Star: "The club noticeboard"
Don't:
- Don’t give an informational notice the appearance of a primary action.
- Don’t shrink interactive controls to make a long Russian title fit.
- Don’t add decorative depth inside a reading card or nested form.
Do:
- Do show seat counts, commitment and difficulty in words or numbers alongside their color cues.
- Do reuse the game card and its missing-cover fallback across browse and selection flows.
- Do keep the active community visible and honor Telegram’s content safe areas.
- Do put routine actions in the Mini App and explain any Telegram handoff at the point of use.
Map: MiniApp/src/app/styles.css
Full: .impeccable/design-full.md (read a section when you need its detail)

## Responsive text and layout

Inherit the browser’s root size. Keep text and shared layout spacing in `rem`, and size padding around labels in `em`. Use bounded fluid headings only where they fit the existing hierarchy, with a root-relative term in the preferred size. Let titles, fields, buttons and actions wrap and grow. Use intrinsic columns and relative breakpoints for changes driven by text. The roster can scroll horizontally within its table.

The shell in `MiniApp/src/app/styles.css` reserves separate rows for the community header and bottom navigation. Only the middle row (`data-page-scroll`) scrolls. Use `pageScroll.ts` for page resets and return positions. Standalone screens can still scroll the document.

Use Telegram’s stable height for a partially open sheet. Expanded and fullscreen views follow the WebView, including device and Telegram insets. A minimized height that cannot fit the measured bars and a touch target must not constrain the reopened app. Keep navigation above an overlaid keyboard. In a short view or with a keyboard, the form action moves into the page flow. Search overlays and dialogs keep their own scroll area. When pinch and the keyboard are both active, use the remaining visual viewport on both axes. Pure pinch preserves the browser’s normal scrolling geometry.

Keep pixel values for thin strokes, cover and icon geometry, the 44 CSS-pixel target floor, and host measurements. Verify actual browser default fonts, 200% page zoom and native text-only enlargement separately. Check keyboard and safe areas independently from desktop browser zoom.
