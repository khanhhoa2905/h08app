// Sketch Arduino cho ứng dụng H08Multispectral
// Giao thức nhận từ app:
//   LED,<id>,ON
//   LED,<id>,OFF
//   LED,ALL,OFF
//
// Ứng dụng hiện tại gửi các ID như:
//   365, 373, 385, 400, 450, 470, 505, 530, 590, 700, 870, 950,
//   WHITE_DIRECT, 870_LEFT, WHITE_LEFT, 870_RIGHT, WHITE_RIGHT,
//   870_BACK, WHITE_BACK, WHITE_COAXIAL
//
// Nếu dùng relay/driver, có thể đổi ACTIVE_STATE thành LOW nếu cần.

struct LightChannelConfig {
  const char* id;
  byte pin;
};

const LightChannelConfig CHANNELS[] = {
  {"365", 2},
  {"373", 3},
  {"385", 4},
  {"400", 5},
  {"450", 6},
  {"470", 7},
  {"505", 8},
  {"530", 9},
  {"590", 10},
  {"700", 11},
  {"870", 12},
  {"950", 13},
  {"WHITE_DIRECT", 14},
  {"870_LEFT", 15},
  {"WHITE_LEFT", 16},
  {"870_RIGHT", 17},
  {"WHITE_RIGHT", 18},
  {"870_BACK", 19},
  {"WHITE_BACK", 20},
  {"WHITE_COAXIAL", 21}
};

const byte CHANNEL_COUNT = sizeof(CHANNELS) / sizeof(CHANNELS[0]);
const bool ACTIVE_STATE = HIGH;  // HIGH = bật trực tiếp; nếu relay active LOW thì đổi thành LOW

void setup() {
  Serial.begin(115200);
  for (byte i = 0; i < CHANNEL_COUNT; i++) {
    pinMode(CHANNELS[i].pin, OUTPUT);
    digitalWrite(CHANNELS[i].pin, !ACTIVE_STATE);
  }
  Serial.println("READY");
}

void loop() {
  if (Serial.available() > 0) {
    String command = Serial.readStringUntil('\n');
    command.trim();

    if (command.length() == 0) {
      return;
    }

    handleCommand(command);
  }
}

void handleCommand(String command) {
  if (command == "PING") {
    Serial.println("OK,H08_CONTROLLER");
    return;
  }

  int firstComma = command.indexOf(',');
  int secondComma = command.indexOf(',', firstComma + 1);

  if (firstComma < 0 || secondComma < 0) {
    Serial.println("ERR:INVALID_COMMAND");
    return;
  }

  String prefix = command.substring(0, firstComma);
  String idText = command.substring(firstComma + 1, secondComma);
  String stateText = command.substring(secondComma + 1);

  prefix.trim();
  idText.trim();
  stateText.trim();

  if (prefix != "LED") {
    Serial.println("ERR:UNKNOWN_PREFIX");
    return;
  }

  bool enable = stateText.equalsIgnoreCase("ON");
  bool disable = stateText.equalsIgnoreCase("OFF");

  if (!enable && !disable) {
    Serial.println("ERR:INVALID_STATE");
    return;
  }

  if (idText.equalsIgnoreCase("ALL")) {
    if (enable) {
      Serial.println("ERR:ONLY_ONE_CHANNEL_ALLOWED");
      return;
    }

    for (byte i = 0; i < CHANNEL_COUNT; i++) {
      setChannelState(CHANNELS[i].pin, false);
    }
    Serial.println("OK:ALL_OFF");
    return;
  }

  byte pin = findPinForId(idText);
  if (pin == 0) {
    Serial.println("ERR:INVALID_CHANNEL");
    return;
  }

  if (enable) {
    // Hardware interlock: one active channel maximum, even if the app gets out of sync.
    for (byte i = 0; i < CHANNEL_COUNT; i++) {
      setChannelState(CHANNELS[i].pin, false);
    }
  }

  setChannelState(pin, enable);
  Serial.println(enable ? "OK:ON" : "OK:OFF");
}

byte findPinForId(String idText) {
  for (byte i = 0; i < CHANNEL_COUNT; i++) {
    if (idText.equalsIgnoreCase(CHANNELS[i].id)) {
      return CHANNELS[i].pin;
    }
  }

  // Hỗ trợ trường hợp app gửi ID kiểu số (ví dụ 1, 2, 3) nếu sau này thay đổi.
  int numericId = idText.toInt();
  if (numericId > 0 && numericId <= CHANNEL_COUNT) {
    return CHANNELS[numericId - 1].pin;
  }

  return 0;
}

void setChannelState(byte pin, bool enable) {
  digitalWrite(pin, enable ? ACTIVE_STATE : !ACTIVE_STATE);
}
