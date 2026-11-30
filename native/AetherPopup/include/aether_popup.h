#ifndef AETHER_POPUP_H
#define AETHER_POPUP_H
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif

enum { AETHER_POPUP_ABI_VERSION = 2 };
enum { AETHER_STRIPS = 0, AETHER_ROWS = 1 };
enum { AETHER_KEEP_OPEN = 1, AETHER_REDUCED_MOTION = 2, AETHER_NO_ACTIVATE = 4 };
enum { AETHER_ENABLED = 1, AETHER_CHECKED = 2, AETHER_MASTER = 4, AETHER_CHECKABLE = 8,
       AETHER_SECTION = 16, AETHER_METER = 32, AETHER_SECONDARY = 64 };
enum { AETHER_SELECTOR_ENABLED = 1, AETHER_DARK = 2 };
enum {
    AETHER_VOLUME = 1, AETHER_MUTE, AETHER_SELECT, AETHER_INVOKE, AETHER_OPENED,
    AETHER_CLOSED, AETHER_VIEWPORT, AETHER_FAILED, AETHER_DRAG, AETHER_MENU, AETHER_LANDED
};
typedef struct { uint32_t kind, id; int32_t value, extra; } AetherAction;
typedef void (__cdecl *AetherActionCallback)(uintptr_t context, AetherAction action);
typedef struct {
    uint32_t size, version, width, height, layout, flags;
    uintptr_t context;
    AetherActionCallback action;
} AetherOptions;
typedef struct { int32_t left, top, right, bottom; } AetherAnchor;
typedef struct { const uint16_t *data; uint32_t length; } AetherText;
typedef struct {
    uint32_t id, flags, color;
    int32_t value, level;
    AetherText label, detail, value_text, right_detail;
} AetherEntry;
typedef struct {
    uint32_t size, flags, selected, reserved;
    AetherText title, status;
    const AetherEntry *entries, *choices, *options;
    uint32_t entry_count, choice_count, option_count;
} AetherModel;
typedef struct { const uint8_t *data; uint32_t width, height; } AetherImage;
typedef struct { uint32_t id; int32_t level; } AetherLevel;

uint32_t __cdecl aether_popup_abi_version(void);
void * __cdecl aether_popup_create(const AetherOptions *options);
int32_t __cdecl aether_popup_height(void *handle, uint32_t height);
int32_t __cdecl aether_popup_anchor(void *handle, AetherAnchor anchor);
int32_t __cdecl aether_popup_submit(void *handle, const AetherModel *model);
int32_t __cdecl aether_popup_levels(void *handle, const AetherLevel *values, uint32_t count);
int32_t __cdecl aether_popup_set_icon(void *handle, uint32_t slot, const AetherImage *image);
int32_t __cdecl aether_popup_show(void *handle);
int32_t __cdecl aether_popup_hide(void *handle);
void __cdecl aether_popup_release(void *handle);

#ifdef __cplusplus
}
#endif
#endif
