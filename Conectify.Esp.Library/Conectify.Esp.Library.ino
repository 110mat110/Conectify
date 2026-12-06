// This is testing file for conectify library. May be used as demo or testing.
#include "TickTimer.h"
#include "Sensors.h"
#include "BaseDevice.h"
#include "DebugMessageLib.h"
#include "MainFunctions.h"
#include "GlobalVariables.h"
#include "DecodingFunctions.h"

#include <Wire.h>
#include <SPI.h>
#include <Preferences.h>
#include <Adafruit_Sensor.h>
#include "Adafruit_BME680.h"

#define NAME "RoomAQI"
#define NoSensors 5
#define NoActuators 0
#define HeightAboveSea 214.0f
#define LED_Red 10
#define LED_Blue 9
#define LED_Green 8
#define Red 2
#define Blue 1
#define Green 0

// PWM configuration
#define LED_FREQ 5000      // 5 kHz PWM
#define LED_RES  8         // 8-bit resolution (0–255)
#define LED_COMMON_ANODE true  // true: LED lights up on LOW (common anode), false: on HIGH (common cathode)
#define LED_WARMUP_PERIOD_MS 3000UL // white breathing period while the gas sensor warms up

#define I2C_FREQ 100000UL  // BME680 supports up to 3.4 MHz, 100 kHz is the standard mode
#define BME_I2C_ADDRESS  BME68X_DEFAULT_ADDRESS // 0x77, some modules use 0x76
#define BME_OVERSAMPLING BME680_OS_2X

// BME680 corrections
#define TEMP_OFFSET         -1.3f  // °C, the sensor is warmed up by the ESP inside the case
#define HUM_OFFSET           0.0f  // %rH
#define PRESSURE_OFFSET_HPA  0.0f  // hPa, fine tuning against a reference station if needed

// Measurement cycle
// The MOX gas sensor gives comparable values only when its heater runs in a constant rhythm,
// so the BME680 is sampled in the background every few seconds (non-blocking) and
// the values are only published when SensoricTimer triggers.
#define BME_SAMPLE_INTERVAL_MS 5000UL
#define BME_READ_MARGIN_MS     20UL   // extra wait after the conversion time reported by the driver
#define BME_MAX_READ_FAILURES  3      // failed readings in a row after which the sensor is considered lost
#define SMOOTHING_TAU_S        60.0f  // smoothing of temperature / humidity / pressure

// Gas sensor auto-calibration
// AQI compares the humidity compensated gas resistance with a "clean air" baseline.
// The baseline is the upper envelope of that signal: it follows cleaner air within minutes and slowly
// sinks otherwise, so sensor drift is followed automatically as long as the room gets aired once in a few days.
// The baseline is stored in flash, so a restart does not start the calibration from scratch.
#define GAS_WARMUP_MS            (5UL * 60UL * 1000UL)  // after power-up the heater plate needs a few minutes to settle
#define GAS_FILTER_TAU_S         30.0f                  // noise filter of the gas signal
#define GAS_BASELINE_RISE_TAU_S  300.0f                 // how fast the baseline follows cleaner air
#define GAS_BASELINE_DECAY_PER_H 0.01f                  // ln units, baseline sinks ~1 %/h when the air is not cleaner
#define GAS_HUMIDITY_SLOPE       0.03f                  // ln(Ohm) per g/m3 of absolute humidity
#define GAS_RATIO_WORST          0.25f                  // resistance / baseline at which the gas score drops to 0
#define GAS_BASELINE_SAVE_MS     (60UL * 60UL * 1000UL) // persist the baseline once per hour
#define GAS_BASELINE_MIN         6.0f                   // sanity range of a stored baseline (ln of ~400 Ohm ...
#define GAS_BASELINE_MAX         17.0f                  // ... ~24 MOhm, humidity compensation included)
#define GAS_PREFS_NAMESPACE      "aqi"
#define GAS_PREFS_KEY            "baseline1"            // change when the compensation formula changes

Adafruit_BME680 bme(&Wire); // I2C
bool bmeReady = false;          // false while the sensor is missing, it is searched for again every BME_SAMPLE_INTERVAL_MS
bool bmeIsReading = false;
unsigned long bmeLastInitMs = 0;
unsigned long bmeLastStartMs = 0;
unsigned long bmeReadyAtMs = 0;
unsigned long bmeLastSampleMs = 0;
int bmeReadFailures = 0;

// Oversampling bits of the ctrl_meas register as InitBme680 sets them. After a power glitch (bad contact)
// the sensor answers again, but with its registers at defaults: 0 there means the measurements are skipped
// and the sensor reports a constant temperature instead of the real one.
const uint8_t BmeCtrlMeasConfigured = (BME_OVERSAMPLING << 5) | (BME_OVERSAMPLING << 2);
const uint8_t BmeCtrlMeasOversamplingMask = 0xFC;

float smoothedTemp = NAN;      // °C, offset applied, NAN while there is no valid measurement
float smoothedHum = NAN;       // %rH, offset applied
float smoothedPressure = NAN;  // Pa, station pressure
float aqi = NAN;               // NAN until the gas sensor is warmed up

float hum_weighting = 0.25f; // so hum effect is 25% of the total air quality score
float gas_weighting = 0.75f; // so gas effect is 75% of the total air quality score

Preferences aqiPrefs;
unsigned long gasWarmupStartMs = 0;
unsigned long gasLastSaveMs = 0;
uint32_t lastGasResistance = 0;
float gasFiltered = NAN;  // ln of the humidity compensated gas resistance, filtered
float gasBaseline = NAN;  // the same signal in clean air
bool gasBaselineDirty = false;

bool ledcInitialized[3] = { false, false, false };
int ledLastDuty[3] = { -1, -1, -1 };

bool InitBme680();
int ReadBmeRegister(uint8_t reg);
void ServiceBme680();
void OnBmeReadFailed(const String &reason);
void SetBmeLost(const String &reason);
void ProcessBmeSample(unsigned long now);
void UpdateGasCalibration(uint32_t gasResistance, float rawTemp, float rawHum, float dtS, unsigned long now);
float CalculateAQI(float lnGasRatio, float humidity);
void LoadGasBaseline();
void SaveGasBaseline(unsigned long now);
void UpdateLeds(float light);
void PublishValues(float light);

void setupLedChannel(int channel, int pin)
{
  // The LEDC timer has to be configured before the pin is attached, ledcAttachPin reads
  // the channel duty and fails with "LEDC is not initialized" otherwise.
  if (ledcSetup(channel, LED_FREQ, LED_RES) == 0)
  {
    DebugMessage("LEDC setup failed for channel " + String(channel));
    return;
  }
  ledcAttachPin(pin, channel);
  ledcInitialized[channel] = true;
}

void setLed(int channel, int intensity)
{
  if (!ledcInitialized[channel])
  {
    return;
  }

  intensity = constrain(intensity, 0, 100);
  int duty = LED_COMMON_ANODE ? map(intensity, 0, 100, 255, 0) : map(intensity, 0, 100, 0, 255);
  if (duty == ledLastDuty[channel])
  {
    return;
  }
  ledLastDuty[channel] = duty;
  ledcWrite(channel, duty);
}

void UserSetupRoutines()
{
  DebugMessage("Initializing!");
  GetGlobalVariables()->SetSensoricTimerInSeconds(60);

  DebugMessage("Setting RGB");
  setupLedChannel(Red, LED_Red);
  setupLedChannel(Green, LED_Green);
  setupLedChannel(Blue, LED_Blue);
  setLed(Red, 0);
  setLed(Green, 0);
  setLed(Blue, 0);
  DebugMessage("Set all RGB to 0");

  const int colors[3] = { Red, Green, Blue };
  for (int c = 0; c < 3; c++)
  {
    for (int i = 0; i <= 100; i++)
    {
      setLed(colors[c], i);
      delay(2);
    }
    for (int i = 100; i >= 0; i--)
    {
      setLed(colors[c], i);
      delay(2);
    }
  }

  LoadGasBaseline();
  gasLastSaveMs = millis();

  // Without the sensor the device keeps running (WiFi, configuration, updates) and searches for it again,
  // the BME680 values are not published meanwhile, so the server reports the device as broken.
  Wire.begin(6, 7, I2C_FREQ);
  if (!InitBme680())
  {
    DebugMessage("BME680 not found (SDA 6, SCL 7, " + String(I2C_FREQ) + " Hz), check wiring! Searching for it again every " + String(BME_SAMPLE_INTERVAL_MS / 1000) + " s");
  }
}

// Finds and configures the sensor, also after it was lost (bad contact, power glitch)
bool InitBme680()
{
  bmeLastInitMs = millis();
  if (!bme.begin(BME_I2C_ADDRESS))
  {
    return false;
  }

  bme.setTemperatureOversampling(BME_OVERSAMPLING);
  bme.setHumidityOversampling(BME_OVERSAMPLING);
  bme.setPressureOversampling(BME_OVERSAMPLING);
  bme.setIIRFilterSize(BME680_FILTER_SIZE_1);
  bme.setGasHeater(320, 150); // 320*C for 150 ms
  bme.setODR(BME68X_ODR_250_MS);
  if ((ReadBmeRegister(BME68X_REG_CTRL_MEAS) & BmeCtrlMeasOversamplingMask) != BmeCtrlMeasConfigured)
  {
    return false; // the contact was lost again while configuring, -1 (no answer) does not match either
  }

  bmeReady = true;
  bmeIsReading = false;
  bmeReadFailures = 0;
  bmeLastStartMs = 0;
  bmeLastSampleMs = 0;         // the first sample is published right away
  gasWarmupStartMs = millis(); // after a power-up the heater plate has to settle again
  DebugMessage("BME680 ready");
  return true;
}

// The driver offers no register access, the register is read over Wire directly. -1 when the sensor does not answer.
int ReadBmeRegister(uint8_t reg)
{
  Wire.beginTransmission(BME_I2C_ADDRESS);
  Wire.write(reg);
  if (Wire.endTransmission(false) != 0) return -1;
  if (Wire.requestFrom((uint8_t)BME_I2C_ADDRESS, (uint8_t)1) != 1) return -1;
  return Wire.read();
}

// Then declare all sensors and actuators
void DeclareSensors()
{
  GetGlobalVariables()->sensorsArr[0] = Sensor("BME680-Temperature", "Temperature", "°C");
  GetGlobalVariables()->sensorsArr[1] = Sensor("BME680-Humidity", "Humidity", "%rH");
  GetGlobalVariables()->sensorsArr[2] = Sensor("BME680-Pressure", "Pressure", "hPa");
  GetGlobalVariables()->sensorsArr[3] = Sensor("BME680-AQI", "AQI", "");
  GetGlobalVariables()->sensorsArr[4] = Sensor("Light", "Light", "%");
}

// This will perform each loop
void UserLoopRoutines()
{
  int raw_light = analogRead(3);
  if (raw_light < 500) raw_light = 0;
  float light = map(raw_light, 0, 4095, 0, 100);

  ServiceBme680();
  UpdateLeds(light);

  if (GetGlobalVariables()->SensoricTimer.IsTriggered())
  {
    PublishValues(light);
  }
}

void UpdateLeds(float light)
{
  if (!bmeReady)
  {
    // sensor missing, red blinks once a second
    setLed(Red, (millis() / 500) % 2 == 0 ? light : 0);
    setLed(Green, 0);
    setLed(Blue, 0);
  }
  else if (smoothedHum > 65)
  {
    setLed(Red, 0);
    setLed(Green, 0);
    setLed(Blue, light);
  }
  else if (isnan(aqi))
  {
    // gas sensor is still warming up, slow white breathing shows the device is alive
    float phase = (millis() % LED_WARMUP_PERIOD_MS) / (float)LED_WARMUP_PERIOD_MS;
    int level = (int)(light * (0.5f - 0.5f * cosf(2.0f * PI * phase)));
    setLed(Red, level);
    setLed(Green, level);
    setLed(Blue, level);
  }
  else if (aqi < 45)
  {
    setLed(Red, light);
    setLed(Green, 0);
    setLed(Blue, 0);
  }
  else if (aqi < 70)
  {
    setLed(Red, light / 2);
    setLed(Green, light / 2);
    setLed(Blue, 0);
  }
  else
  {
    setLed(Red, 0);
    setLed(Green, light);
    setLed(Blue, 0);
  }
}

void PublishValues(float light)
{
  if (!isnan(smoothedTemp))
  {
    float pressure = smoothedPressure / 100.0f * powf(1.0f - (0.0065f * HeightAboveSea) / (smoothedTemp + 0.0065f * HeightAboveSea + 273.15f), -5.257f) + PRESSURE_OFFSET_HPA;

    GetGlobalVariables()->sensorsArr[0].SetNumericValue(smoothedTemp);
    GetGlobalVariables()->sensorsArr[1].SetNumericValue(smoothedHum);
    GetGlobalVariables()->sensorsArr[2].SetNumericValue(pressure);
  }

  if (!isnan(aqi))
  {
    DebugMessage("AQI: gas " + String(lastGasResistance) + " Ohm, filtered " + String(gasFiltered, 3) + ", baseline " + String(gasBaseline, 3) + ", ratio " + String(expf(gasFiltered - gasBaseline) * 100.0f, 1) + " %, AQI " + String(aqi, 1));
    GetGlobalVariables()->sensorsArr[3].SetNumericValue(aqi);
  }
  else if (bmeReady)
  {
    DebugMessage("AQI: gas sensor warming up, gas " + String(lastGasResistance) + " Ohm");
  }

  GetGlobalVariables()->sensorsArr[4].SetNumericValue(light);
}

float Smooth(float current, float sample, float dtS, float tauS)
{
  if (isnan(current)) return sample;
  return current + (1.0f - expf(-dtS / tauS)) * (sample - current);
}

// Absolute humidity in g/m3 (Magnus formula)
float AbsoluteHumidity(float tempC, float relHum)
{
  float saturation = 6.112f * expf((17.62f * tempC) / (243.12f + tempC)); // hPa
  return 216.7f * (relHum / 100.0f * saturation) / (273.15f + tempC);
}

// Non-blocking BME680 reading, a new measurement starts every BME_SAMPLE_INTERVAL_MS.
// A missing or lost sensor is searched for again in the same rhythm.
void ServiceBme680()
{
  unsigned long now = millis();
  if (!bmeReady)
  {
    if (now - bmeLastInitMs >= BME_SAMPLE_INTERVAL_MS) InitBme680();
    return;
  }

  if (!bmeIsReading)
  {
    if (bmeLastStartMs != 0 && now - bmeLastStartMs < BME_SAMPLE_INTERVAL_MS) return;

    bmeLastStartMs = now;
    bmeReadyAtMs = bme.beginReading();
    if (bmeReadyAtMs == 0)
    {
      OnBmeReadFailed("cannot start a measurement");
      return;
    }
    bmeIsReading = true;
    return;
  }

  if ((long)(now - bmeReadyAtMs) < (long)BME_READ_MARGIN_MS) return;

  bmeIsReading = false;
  if (!bme.endReading())
  {
    OnBmeReadFailed("reading failed");
    return;
  }

  int ctrlMeas = ReadBmeRegister(BME68X_REG_CTRL_MEAS);
  if (ctrlMeas < 0)
  {
    OnBmeReadFailed("no answer");
    return;
  }
  if ((ctrlMeas & BmeCtrlMeasOversamplingMask) != BmeCtrlMeasConfigured)
  {
    SetBmeLost("the sensor was reset (bad contact or power glitch), its readings are not measurements");
    return;
  }
  if (bme.temperature < -40.0f || bme.temperature > 85.0f || bme.pressure < 30000.0f || bme.pressure > 110000.0f)
  {
    OnBmeReadFailed("values out of the sensor range: " + String(bme.temperature, 1) + " °C, " + String(bme.pressure / 100.0f, 1) + " hPa");
    return;
  }

  bmeReadFailures = 0;
  ProcessBmeSample(now);
}

// A single failure can be noise on the bus, the last values stay valid until BME_MAX_READ_FAILURES in a row
void OnBmeReadFailed(const String &reason)
{
  bmeReadFailures++;
  DebugMessage("BME680: " + reason + " (" + String(bmeReadFailures) + "/" + String(BME_MAX_READ_FAILURES) + ")");
  if (bmeReadFailures >= BME_MAX_READ_FAILURES)
  {
    SetBmeLost("no valid reading");
  }
}

// The values measured so far are dropped instead of publishing frozen or made-up ones:
// the BME680 sensors get no values until the sensor works again, so the server reports the device as broken
void SetBmeLost(const String &reason)
{
  DebugMessage("BME680 lost: " + reason + ". Searching for it again every " + String(BME_SAMPLE_INTERVAL_MS / 1000) + " s");
  bmeReady = false;
  bmeIsReading = false;
  bmeLastInitMs = millis();
  smoothedTemp = NAN;
  smoothedHum = NAN;
  smoothedPressure = NAN;
  gasFiltered = NAN;
  aqi = NAN;
}

void ProcessBmeSample(unsigned long now)
{
  bool firstSample = bmeLastSampleMs == 0;
  float dtS = firstSample ? BME_SAMPLE_INTERVAL_MS / 1000.0f : (now - bmeLastSampleMs) / 1000.0f;
  bmeLastSampleMs = now;

  smoothedTemp = Smooth(smoothedTemp, bme.temperature + TEMP_OFFSET, dtS, SMOOTHING_TAU_S);
  smoothedHum = Smooth(smoothedHum, constrain(bme.humidity + HUM_OFFSET, 0.0f, 100.0f), dtS, SMOOTHING_TAU_S);
  smoothedPressure = Smooth(smoothedPressure, (float)bme.pressure, dtS, SMOOTHING_TAU_S);

  bool aqiWasReady = !isnan(aqi);
  UpdateGasCalibration(bme.gas_resistance, bme.temperature, bme.humidity, dtS, now);

  // publish right away instead of waiting a whole SensoricTimer period
  if (firstSample || (!aqiWasReady && !isnan(aqi)))
  {
    GetGlobalVariables()->SensoricTimer.SetForceTrigger();
  }
}

void UpdateGasCalibration(uint32_t gasResistance, float rawTemp, float rawHum, float dtS, unsigned long now)
{
  if (gasResistance == 0) return; // heater was not stable, the reading is not valid
  lastGasResistance = gasResistance;

  if (now - gasWarmupStartMs < GAS_WARMUP_MS) return;

  // MOX resistance drops with humidity, compensate it so humidity changes are not reported as pollution.
  // The die temperature and humidity are used on purpose, absolute humidity does not depend on the offset.
  float compensated = logf((float)gasResistance) + GAS_HUMIDITY_SLOPE * AbsoluteHumidity(rawTemp, rawHum);
  gasFiltered = Smooth(gasFiltered, compensated, dtS, GAS_FILTER_TAU_S);

  if (isnan(gasBaseline))
  {
    DebugMessage("AQI: no stored baseline, calibration starts from the current air");
    gasBaseline = gasFiltered;
  }
  else if (gasFiltered > gasBaseline)
  {
    gasBaseline += (1.0f - expf(-dtS / GAS_BASELINE_RISE_TAU_S)) * (gasFiltered - gasBaseline);
  }
  else
  {
    gasBaseline -= GAS_BASELINE_DECAY_PER_H * dtS / 3600.0f;
  }
  gasBaselineDirty = true;

  if (now - gasLastSaveMs >= GAS_BASELINE_SAVE_MS)
  {
    SaveGasBaseline(now);
  }

  aqi = CalculateAQI(gasFiltered - gasBaseline, smoothedHum);
}

// 100 = best air, 0 = worst
float CalculateAQI(float lnGasRatio, float humidity)
{
  // -------- GAS % --------
  // 100 % at the clean air baseline, 0 % at GAS_RATIO_WORST of it.
  // Logarithmic scale, because MOX resistance depends on gas concentration by a power law.
  float gasPercent = 100.0f * (1.0f + lnGasRatio / logf(1.0f / GAS_RATIO_WORST));
  gasPercent = constrain(gasPercent, 0.0f, 100.0f);

  // -------- HUMIDITY % --------
  // Deviation from ideal 50 %RH, max reasonable deviation is ±50 → 0 %
  float humidityDeviation = fabsf(humidity - 50.0f);
  if (humidityDeviation > 50.0f) humidityDeviation = 50.0f;
  float humidityPercent = 100.0f - humidityDeviation * 2.0f;

  // -------- AQI --------
  float result = (gas_weighting * gasPercent) + (hum_weighting * humidityPercent);
  return constrain(result, 0.0f, 100.0f);
}

void LoadGasBaseline()
{
  aqiPrefs.begin(GAS_PREFS_NAMESPACE, false);
  float stored = aqiPrefs.isKey(GAS_PREFS_KEY) ? aqiPrefs.getFloat(GAS_PREFS_KEY, NAN) : NAN;
  aqiPrefs.end();

  if (!isnan(stored) && stored > GAS_BASELINE_MIN && stored < GAS_BASELINE_MAX)
  {
    gasBaseline = stored;
    DebugMessage("AQI: loaded gas baseline " + String(gasBaseline, 3));
  }
  else
  {
    DebugMessage("AQI: no gas baseline stored");
  }
}

void SaveGasBaseline(unsigned long now)
{
  gasLastSaveMs = now;
  if (!gasBaselineDirty || isnan(gasBaseline)) return;

  aqiPrefs.begin(GAS_PREFS_NAMESPACE, false);
  aqiPrefs.putFloat(GAS_PREFS_KEY, gasBaseline);
  aqiPrefs.end();
  gasBaselineDirty = false;
  DebugMessage("AQI: saved gas baseline " + String(gasBaseline, 3));
}

#pragma region HiddenRoutines
void setup()
{
  StartupMandatoryRoutine(NoSensors, NoActuators, DeclareSensors);
  UserSetupRoutines();
}

void loop()
{
  LoopMandatoryRoutines();
  UserLoopRoutines();
}
#pragma endregion
