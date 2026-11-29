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
    fontSize: "clamp(1.55rem, 4vw, 2rem)"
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
  space-1: "4px"
  space-2: "8px"
  space-3: "12px"
  space-4: "16px"
  space-5: "24px"
  space-6: "32px"
components:
  button-primary:
    backgroundColor: "{colors.primary}"
    textColor: "{colors.button-text}"
    rounded: "{rounded.control}"
    padding: "10px 16px"
  button-secondary:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.text}"
    rounded: "{rounded.control}"
    padding: "10px 16px"
  button-ghost:
    rounded: "{rounded.control}"
    padding: "10px 16px"
  button-danger:
    rounded: "{rounded.control}"
    padding: "10px 16px"
  field:
    rounded: "{rounded.control}"
    padding: "10px 12px"
  badge:
    rounded: "{rounded.pill}"
    padding: "4px 8px"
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
    padding: "16px"
---

# OyinQ Design System

<!-- impeccable:design-map -->
Name: OyinQ
Colors: primary: primary #2878c8; secondary: success #287a50; neutral: button-text #fff; secondary: attention #8a6500; secondary: danger #c63e3e; secondary: interest #6d50aa; secondary: club #3f82c5 (+4 more in the sidecar)
Fonts: Inter (page, body)
Spacing: space-1 4px, space-2 8px, space-3 12px, space-4 16px, space-5 24px, space-6 32px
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
