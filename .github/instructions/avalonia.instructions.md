---
applyTo: "**/*.axaml,**/*.axaml.cs,**/Views/**/*.cs,**/ViewModels/**/*.cs,**/*ViewModel.cs,**/*.resx"
---

# Avalonia MVVM

- Keep layout, bindings and visual behavior in Avalonia views. Expose state and cancellable commands from view models; keep inference, permission policy and persistence out of views. Prefer typed compiled bindings.
- Dispatch UI state updates to the UI thread. Show progress and distinct empty, unavailable, denied, failed and pending-review states. Prevent duplicate submissions without trapping focus.
- Show what will change and where. Give users an explicit approve action and a keyboard-accessible way to decline. Closing a dialog must not grant permission.
- Use native controls, accessible names, predictable tab order, visible focus and text alternatives for color or icons. Verify announcements and focus return when a review closes.
- Localize complete messages, including errors and accessible labels. Use culture-aware formatting, flexible sizing and layouts that tolerate long translations, scaling and platform font differences.
