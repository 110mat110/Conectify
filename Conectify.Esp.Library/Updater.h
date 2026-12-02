#ifndef UPDATER_H
#define UPDATER_H

#include <Arduino.h>

// Firmware update from the update server, checked every 10 minutes.
class Updater
{
public:
    Updater();

    // force: check now, without waiting for the 10 minute interval
    void TryUpdate(const char* token, bool force = false);
    void TryUpdate(const char* token, const char* baseUrl, bool force);

private:
    unsigned long lastCheck;
};
#endif
