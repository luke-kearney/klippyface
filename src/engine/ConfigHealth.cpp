#include "engine/ConfigHealth.h"

#include <freertos/FreeRTOS.h>

static const char* TAG = "CONFIG";

static portMUX_TYPE s_lock = portMUX_INITIALIZER_UNLOCKED;
static char s_reason[ConfigHealth::REASON_LEN] = "";
static uint32_t s_version = 0;

void ConfigHealth::fail(const char* reason) {
    portENTER_CRITICAL(&s_lock);
    strlcpy(s_reason, reason, sizeof(s_reason));
    s_version++;
    portEXIT_CRITICAL(&s_lock);
    Serial.printf("[%s] Config not loaded (%s): keeping the one in use\n", TAG, reason);
}

void ConfigHealth::ok() {
    portENTER_CRITICAL(&s_lock);
    if (s_reason[0] != '\0') {
        s_reason[0] = '\0';
        s_version++;
    }
    portEXIT_CRITICAL(&s_lock);
}

bool ConfigHealth::error(char* out, size_t size) {
    portENTER_CRITICAL(&s_lock);
    strlcpy(out, s_reason, size);
    portEXIT_CRITICAL(&s_lock);
    return out[0] != '\0';
}

uint32_t ConfigHealth::version() {
    portENTER_CRITICAL(&s_lock);
    uint32_t version = s_version;
    portEXIT_CRITICAL(&s_lock);
    return version;
}
