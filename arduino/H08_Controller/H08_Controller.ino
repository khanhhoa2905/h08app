/*
  H08 Multispectral Controller
  Board khuyen nghi: Arduino Mega 2560

  Protocol tu app WPF:
    LED,<ID>,ON
    LED,<ID>,OFF
    LED,ALL,OFF
    MOTOR,ON
    MOTOR,OFF

  Luu y phan cung:
    - Khong cap LED cong suat truc tiep tu chan Arduino.
    - Moi kenh LED nen qua MOSFET/driver/relay rieng.
    - Motor nen qua relay, MOSFET, hoac driver phu hop dong tai.
*/

#define SERIAL_BAUD 115200

// Doi thanh LOW neu mach relay/driver cua ban kich muc thap.
const uint8_t LED_ON_LEVEL = HIGH;
const uint8_t LED_OFF_LEVEL = LOW;
const uint8_t MOTOR_ON_LEVEL = HIGH;
const uint8_t MOTOR_OFF_LEVEL = LOW;

struct LightChannel {
  const char* id;
  uint8_t pin;
};

// Pin mapping cho Arduino Mega 2560.
// Co the doi lai pin theo mach that cua ban.
LightChannel lights[] = {
  {"365", 22},
  {"373", 23},
  {"385", 24},
  {"400", 25},
  {"450", 26},
  {"470", 27},
  {"505", 28},
  {"530", 29},
  {"590", 30},
  {"700", 31},
  {"870", 32},
  {"950", 33},
  {"WHITE_DIRECT", 34},
  {"870_LEFT", 35},
  {"WHITE_LEFT", 36},
  {"870_RIGHT", 37},
  {"WHITE_RIGHT", 38},
  {"870_BACK", 39},
  {"WHITE_BACK", 40},
  {"WHITE_COAXIAL", 41}
};

const uint8_t LIGHT_COUNT = sizeof(lights) / sizeof(lights[0]);
const uint8_t MOTOR_PIN = 42;

int activeLightIndex = -1;
bool motorIsOn = false;

char lineBuffer[96];
uint8_t lineIndex = 0;
bool discardingOversizedLine = false;

void setup() {
  Serial.begin(SERIAL_BAUD);

  for (uint8_t i = 0; i < LIGHT_COUNT; i++) {
    pinMode(lights[i].pin, OUTPUT);
    digitalWrite(lights[i].pin, LED_OFF_LEVEL);
  }

  pinMode(MOTOR_PIN, OUTPUT);
  digitalWrite(MOTOR_PIN, MOTOR_OFF_LEVEL);

  Serial.println("OK,H08_CONTROLLER_READY");
}

void loop() {
  readSerialLine();
}

void readSerialLine() {
  while (Serial.available() > 0) {
    char c = (char)Serial.read();

    if (c == '\r') {
      continue;
    }

    if (discardingOversizedLine) {
      if (c == '\n') {
        discardingOversizedLine = false;
        lineIndex = 0;
      }
      continue;
    }

    if (c == '\n') {
      lineBuffer[lineIndex] = '\0';
      handleCommand(lineBuffer);
      lineIndex = 0;
      return;
    }

    if (lineIndex < sizeof(lineBuffer) - 1) {
      lineBuffer[lineIndex++] = c;
    } else {
      lineIndex = 0;
      discardingOversizedLine = true;
      Serial.println("ERR,COMMAND_TOO_LONG");
    }
  }
}

void handleCommand(char* line) {
  trimSpaces(line);

  if (line[0] == '\0') {
    return;
  }

  char* part1 = strtok(line, ",");
  char* part2 = strtok(NULL, ",");
  char* part3 = strtok(NULL, ",");

  if (part1 == NULL) {
    Serial.println("ERR,EMPTY_COMMAND");
    return;
  }

  if (equals(part1, "LED")) {
    handleLedCommand(part2, part3);
    return;
  }

  if (equals(part1, "MOTOR")) {
    handleMotorCommand(part2);
    return;
  }

  if (equals(part1, "PING")) {
    Serial.println("OK,PONG");
    return;
  }

  Serial.print("ERR,UNKNOWN_COMMAND,");
  Serial.println(part1);
}

void handleLedCommand(const char* lightId, const char* action) {
  if (lightId == NULL || action == NULL) {
    Serial.println("ERR,LED_BAD_FORMAT");
    return;
  }

  if (equals(lightId, "ALL") && equals(action, "OFF")) {
    allLightsOff();
    Serial.println("OK,LED,ALL,OFF");
    return;
  }

  int index = findLightIndex(lightId);
  if (index < 0) {
    Serial.print("ERR,LED_UNKNOWN_ID,");
    Serial.println(lightId);
    return;
  }

  if (equals(action, "ON")) {
    turnLightOn(index);
    return;
  }

  if (equals(action, "OFF")) {
    turnLightOff(index);
    return;
  }

  Serial.print("ERR,LED_UNKNOWN_ACTION,");
  Serial.println(action);
}

void turnLightOn(int index) {
  // Interlock: always switch the old channel off before enabling the new one.
  if (activeLightIndex >= 0 && activeLightIndex != index) {
    digitalWrite(lights[activeLightIndex].pin, LED_OFF_LEVEL);
  }

  digitalWrite(lights[index].pin, LED_ON_LEVEL);
  activeLightIndex = index;

  Serial.print("OK,LED,");
  Serial.print(lights[index].id);
  Serial.println(",ON");
}

void turnLightOff(int index) {
  digitalWrite(lights[index].pin, LED_OFF_LEVEL);

  if (activeLightIndex == index) {
    activeLightIndex = -1;
  }

  Serial.print("OK,LED,");
  Serial.print(lights[index].id);
  Serial.println(",OFF");
}

void allLightsOff() {
  for (uint8_t i = 0; i < LIGHT_COUNT; i++) {
    digitalWrite(lights[i].pin, LED_OFF_LEVEL);
  }

  activeLightIndex = -1;
}

void handleMotorCommand(const char* action) {
  if (action == NULL) {
    Serial.println("ERR,MOTOR_BAD_FORMAT");
    return;
  }

  if (equals(action, "ON")) {
    digitalWrite(MOTOR_PIN, MOTOR_ON_LEVEL);
    motorIsOn = true;
    Serial.println("OK,MOTOR,ON");
    return;
  }

  if (equals(action, "OFF")) {
    digitalWrite(MOTOR_PIN, MOTOR_OFF_LEVEL);
    motorIsOn = false;
    Serial.println("OK,MOTOR,OFF");
    return;
  }

  Serial.print("ERR,MOTOR_UNKNOWN_ACTION,");
  Serial.println(action);
}

int findLightIndex(const char* id) {
  for (uint8_t i = 0; i < LIGHT_COUNT; i++) {
    if (equals(id, lights[i].id)) {
      return i;
    }
  }

  return -1;
}

bool equals(const char* a, const char* b) {
  if (a == NULL || b == NULL) {
    return false;
  }

  return strcmp(a, b) == 0;
}

void trimSpaces(char* text) {
  if (text == NULL) {
    return;
  }

  char* first = text;
  while (*first == ' ' || *first == '\t') {
    first++;
  }

  if (first != text) {
    memmove(text, first, strlen(first) + 1);
  }

  int len = strlen(text);
  while (len > 0 && (text[len - 1] == ' ' || text[len - 1] == '\t')) {
    text[len - 1] = '\0';
    len--;
  }
}
