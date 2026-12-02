#ifndef TickTimer_h
#define TickTimer_h

#include <Arduino.h>

class TickTimer
{
    public:
        TickTimer(int defaultIntervalInSeconds);
        void ResetTimer();
        bool IsTriggered();
        bool IsTriggeredNoReset();
        void SetForceTrigger();
        unsigned long SecondsSincePrevious();
        unsigned long MillisSincePrevious();
        unsigned long intervalMS; //interval is in miliseconds
    private :
        unsigned long previousTrigger;
        bool forceTrigger;
};

// Milliseconds since boot, 64 bit, so it does not overflow after 49.7 days like millis()
uint64_t MonotonicMillis();
String Uint64ToString(uint64_t value);

// Server time (unix milliseconds), synchronised from the server
class Time {
    public:
        Time();
        // Sets the current server time
        void decodeTime(uint64_t serverTimeMs);
        uint64_t Now() const;
        String ToJSONString() const;
        bool IsSynced() const;
    private:
        int64_t offsetMs; // server time minus MonotonicMillis()
        bool synced;
};

#endif
