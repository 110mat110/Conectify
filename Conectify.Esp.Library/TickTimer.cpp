#include <Arduino.h>
#include "TickTimer.h"

#if defined(ESP32)
#include <esp_timer.h>
#endif

TickTimer::TickTimer(int defaultIntervalInSeconds)
{
  previousTrigger = 0;
  intervalMS = defaultIntervalInSeconds * 1000;
  forceTrigger = false;
}
unsigned long TickTimer::MillisSincePrevious()
{
  return millis() - previousTrigger;
}
unsigned long TickTimer::SecondsSincePrevious()
{
  return MillisSincePrevious() / 1000;
}
bool TickTimer::IsTriggered()
{
  bool res = (MillisSincePrevious() >= intervalMS || forceTrigger);
  if (res)
    ResetTimer();
  return res;
}

bool TickTimer::IsTriggeredNoReset()
{
  return (MillisSincePrevious() >= intervalMS || forceTrigger);
}
void TickTimer::ResetTimer()
{
  previousTrigger = millis();
  forceTrigger = false;
}

void TickTimer::SetForceTrigger()
{
  forceTrigger = true;
}

uint64_t MonotonicMillis()
{
#if defined(ESP32)
  return (uint64_t)esp_timer_get_time() / 1000ULL;
#else
  return micros64() / 1000ULL;
#endif
}

String Uint64ToString(uint64_t value)
{
  char buffer[21];
  char *p = buffer + sizeof(buffer) - 1;
  *p = '\0';
  do
  {
    *--p = (char)('0' + value % 10);
    value /= 10;
  } while (value > 0);
  return String(p);
}

Time::Time()
{
  offsetMs = 0;
  synced = false;
}

void Time::decodeTime(uint64_t serverTimeMs)
{
  offsetMs = (int64_t)serverTimeMs - (int64_t)MonotonicMillis();
  synced = true;
}

// Before the first synchronisation it returns milliseconds since boot
uint64_t Time::Now() const
{
  return (uint64_t)((int64_t)MonotonicMillis() + offsetMs);
}

String Time::ToJSONString() const
{
  return Uint64ToString(Now());
}

bool Time::IsSynced() const
{
  return synced;
}
