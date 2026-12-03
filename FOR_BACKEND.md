# AeroChat — Руководство по интеграции бэкенда (FOR_BACKEND)

> **Назначение документа:** Данное руководство предназначено для бэкенд-разработчиков и архитекторов. Оно описывает текущую архитектуру клиентского приложения **AeroChat**, контракты сервисов, структуру данных, спецификацию REST API и Real-Time (SignalR/WebSocket), а также содержит пошаговую инструкцию по замене моковых сервисов на боевой сервер.

---

## 1. Обзор архитектуры клиента

Клиент **AeroChat** разработан на платформе **Avalonia UI 11** (.NET 10) с использованием паттерна **MVVM** и библиотеки **CommunityToolkit.Mvvm**.

### 1.1. Главный архитектурный принцип: Изоляция через сервисные контракты
Интерфейс приложения (`Views` и `ViewModels`) **полностью изолирован** от сетевого слоя, базы данных и деталей реализации бэкенда:
- Ни одна `View` (XAML) или `ViewModel` не делает прямых HTTP-запросов и не знает о сокетах.
- Всё взаимодействие с данными и внешним миром происходит строго через **4 интерфейса**, расположенных в каталоге `AeroChat/Services/`:
  1. `IAuthService` — сессии, авторизация, регистрация, текущий пользователь.
  2. `IChatService` — получение диалогов, отправка сообщений, создание/удаление чатов, настройки чата.
  3. `ISettingsService` — пользовательские предпочтения (темы, звуки, уведомления).
  4. `ICallService` — аудио- и видеозвонки, статус линии, журнал звонков.

### 1.2. Точка композиции (Composition Root)
Замена моковых данных на реальный бэкенд происходит в одном месте — в файле [`App.axaml.cs`]

```csharp
// Текущая моковая инициализация:
var authService = new MockAuthService();
var settingsService = new MockSettingsService();
var callService = new MockCallService();
var chatService = new MockChatService();

// Целевая боевая инициализация (пример):
var authService = new RemoteAuthService(httpClient, tokenStorage);
var settingsService = new RemoteSettingsService(httpClient, authService);
var chatService = new SignalRChatService(hubConnection, httpClient, authService);
var callService = new WebRtcCallService(hubConnection, authService);
```
При замене моковых классов на боевые **не требуется менять ни одной строчки XAML-разметки или логики во ViewModels**.

---

## 2. Что и как работает сейчас (Текущее состояние)

### 2.1. Поток аутентификации (`IAuthService`)
- **Экран входа (`LoginView.axaml` / `LoginViewModel.cs`):**
  - При запуске приложения проверяется `IAuthService.IsAuthenticated`. Если `false`, пользователю отображается экран приветствия в стиле Windows XP / Frutiger Aero.
  - Форма поддерживает два режима: **Вход** (Username/Email + Password) и **Регистрация** (Display Name + Username/Email + Password + Confirm Password).
  - Слева отображается список быстрых аккаунтов (сейчас сидируются профили Alex Chen, Maya Lin, Guest).
  - Под формой находятся 3 кнопки входа через внешние сервисы: **Google**, **GitHub**, **LinkedIn** (на клиенте привязаны команды-заглушки `LoginWithGoogleCommand`, `LoginWithGitHubCommand`, `LoginWithLinkedInCommand`).
- **Контракт интерфейса `IAuthService`:**
  ```csharp
  public interface IAuthService
  {
      User? CurrentUser { get; }
      bool IsAuthenticated { get; }
      event EventHandler<User?>? AuthStateChanged;

      Task<bool> LoginAsync(string usernameOrEmail, string password, CancellationToken cancellationToken = default);
      Task<bool> RegisterAsync(string displayName, string usernameOrEmail, string password, CancellationToken cancellationToken = default);
      Task LogoutAsync(CancellationToken cancellationToken = default);
  }
  ```
- **События:** При успешном вызове `LoginAsync` или `RegisterAsync` сервис устанавливает свойство `CurrentUser` и триггерит событие `AuthStateChanged`. `MainViewModel` ловит его и автоматически переключает интерфейс с `LoginView` на `MainWindow` (основной чат).

### 2.2. Чаты и сообщения (`IChatService`)
- **Список диалогов:** Хранится в потокобезопасной `ObservableCollection<Chat> Chats`. `MainViewModel` автоматически фильтрует их по строке поиска (`SearchText`) в свойство `VisibleChats`.
- **Контракт интерфейса `IChatService`:**
  ```csharp
  public interface IChatService
  {
      ObservableCollection<Chat> Chats { get; }

      Task<IReadOnlyList<Chat>> GetChatsAsync(CancellationToken cancellationToken = default);
      Task<Message> SendMessageAsync(string chatId, string body, CancellationToken cancellationToken = default);
      void MarkAsRead(string chatId);
      Chat? GetChat(string chatId);
      Task<Chat> CreateChatAsync(string displayName, string? avatarColor = null, CancellationToken cancellationToken = default);
      Task UpdateChatSettingsAsync(string chatId, bool isMuted, bool isPinned, CancellationToken cancellationToken = default);
      Task DeleteChatAsync(string chatId, CancellationToken cancellationToken = default);
  }
  ```
- **Отправка сообщения:** Пользователь вводит текст в поле ввода и нажимает Enter или кнопку отправки («самолётик»). Метод `SendMessageAsync` создаёт исходящее сообщение (`IsOutgoing = true`), добавляет его в коллекцию сообщений выбранного чата (`chat.Messages.Add(msg)`), обновляет `chat.PreviewText`, `chat.LastMessageTime` и вызывает событие скролла к последнему элементу.
- **Прочтение сообщений:** Метод `MarkAsRead(chatId)` сбрасывает счётчик `chat.UnreadCount = 0` и проставляет флаг `IsRead = true` для входящих сообщений.

### 2.3. Настройки пользователя (`ISettingsService`)
- **Контракт интерфейса `ISettingsService`:**
  ```csharp
  public interface ISettingsService
  {
      AppSettings Settings { get; }
      event EventHandler<AppSettings>? SettingsChanged;

      Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken = default);
      Task SaveSettingsAsync(CancellationToken cancellationToken = default);
      void ResetToDefaults();
  }
  ```
- **Параметры (`AppSettings`):**
  - `SoundVolume` (double, 0..100) — громкость звуков Aero.
  - `PlaySoundOnMessage` (bool) — проигрывание звука при новом сообщении.
  - `ShowDesktopNotifications` (bool) — системные уведомления.
  - `EnableAeroGlass` (bool) — включение размытия и стекла.
  - `ThemeName` (string) — "Aero Royale", "Windows XP Luna", "Vista Glass".
  - `StartMinimized` (bool) — запуск в трее.
  - `ShowOnlineStatus` (bool) — трансляция статуса «в сети».

### 2.4. Звонки и видеосвязь (`ICallService`)
- **Контракт интерфейса `ICallService`:**
  ```csharp
  public interface ICallService
  {
      CallSession? ActiveCall { get; }
      bool IsInCall { get; }
      ObservableCollection<CallHistoryItem> CallHistory { get; }
      event EventHandler<CallSession?>? ActiveCallChanged;

      Task<CallSession> StartCallAsync(Chat targetChat, CallType callType, CancellationToken cancellationToken = default);
      Task EndCallAsync(CancellationToken cancellationToken = default);
      Task ToggleMuteAsync(CancellationToken cancellationToken = default);
      Task ToggleVideoAsync(CancellationToken cancellationToken = default);
  }
  ```
- **Жизненный цикл сессии звонка (`CallSession`):**
  `Idle` → `Ringing` (гудки) → `Connected` (разговор, тикает таймер) → `Ended` (завершён).
  В `MainViewModel` при активном звонке открывается специальная модальная стеклянная панель управления вызовом (с кнопками отключения микрофона, видео и красной кнопкой отбоя).

---

## 3. Модели данных (DTO и схемы JSON)

Все модели клиента наследуются от `ObservableObject` и ожидают следующие структуры данных:

### 3.1. Пользователь (`User`)
```json
{
  "id": "u-alex-chen",
  "displayName": "Alex Chen",
  "avatarInitials": "AC",
  "avatarColor": "#4FA8E8",
  "isOnline": true,
  "avatarUri": "https://cdn.aero.chat/avatars/alex.png",
  "username": "alex",
  "email": "alex.chen@aero.chat",
  "statusMessage": "Enjoying the Aero glass vibes 🌿"
}
```

### 3.2. Чат / Диалог (`Chat`)
```json
{
  "id": "c-alex-chen",
  "displayName": "Alex Chen",
  "avatarInitials": "AC",
  "avatarColor": "#4FA8E8",
  "isOnline": true,
  "previewText": "Hey! Did you check out the new Aero design?",
  "lastMessageTime": "10:42",
  "unreadCount": 0,
  "isMuted": false,
  "isPinned": false,
  "customTheme": null,
  "notificationSoundEnabled": true,
  "messages": [
    {
      "id": "m-101",
      "body": "Hey! Did you check out the new Aero design?",
      "timestamp": "10:42",
      "isOutgoing": false,
      "isRead": true
    }
  ]
}
```

### 3.3. Сообщение (`Message`)
```json
{
  "id": "m-102",
  "chatId": "c-alex-chen",
  "senderId": "u-alex-chen",
  "body": "Yes, the glossy buttons look phenomenal!",
  "timestamp": "10:43",
  "isOutgoing": true,
  "isRead": true
}
```
> **Важно:** Свойство `isOutgoing` на клиенте вычисляется как `senderId == CurrentUser.Id`.

### 3.4. Запись журнала звонков (`CallHistoryItem`)
```json
{
  "id": "call-rec-901",
  "contactName": "Alex Chen",
  "avatarInitials": "AC",
  "avatarColor": "#4FA8E8",
  "callType": "Video",      // "Audio" | "Video"
  "direction": "Incoming",  // "Incoming" | "Outgoing" | "Missed"
  "timestamp": "Today, 09:15",
  "durationText": "12m 45s"
}
```

---

## 4. Спецификация REST API

Для полноценной работы бэкенда рекомендуется реализовать стандартный RESTful API (ASP.NET Core / FastAPI / Go / NestJS).

### 4.1. Аутентификация и сессии

#### `POST /api/v1/auth/login`
- **Request:**
  ```json
  {
    "usernameOrEmail": "alex.chen@aero.chat",
    "password": "SecretPassword123"
  }
  ```
- **Response 200 OK:**
  ```json
  {
    "accessToken": "eyJhbGciOi...",
    "refreshToken": "d8f1e0a2...",
    "expiresIn": 3600,
    "user": {
      "id": "u-alex-chen",
      "displayName": "Alex Chen",
      "avatarInitials": "AC",
      "avatarColor": "#4FA8E8",
      "username": "alex",
      "email": "alex.chen@aero.chat",
      "statusMessage": "Enjoying the Aero glass vibes 🌿"
    }
  }
  ```

#### `POST /api/v1/auth/register`
- **Request:**
  ```json
  {
    "displayName": "Alex Chen",
    "usernameOrEmail": "alex",
    "password": "SecretPassword123"
  }
  ```
- **Response 201 Created:** Тот же формат, что и при Login.

#### `POST /api/v1/auth/refresh`
- **Request:** `{ "refreshToken": "..." }`
- **Response 200 OK:** Новая пара `accessToken` + `refreshToken`.

#### `POST /api/v1/auth/logout`
- **Headers:** `Authorization: Bearer <token>`
- **Response 200 OK:** Инвалидация refresh-токена.

#### `POST /api/v1/auth/oauth/{provider}` (Google, GitHub, LinkedIn)
- **Request:**
  ```json
  {
    "authorizationCode": "4/0AWgavdf...",
    "redirectUri": "http://localhost:5000/oauth-callback"
  }
  ```
- **Response 200 OK:** Возвращает `accessToken`, `refreshToken` и профиль `user`.

---

### 4.2. Чаты и сообщения

#### `GET /api/v1/chats`
- **Headers:** `Authorization: Bearer <token>`
- **Response 200 OK:** Список диалогов текущего пользователя с последним сообщением и счётчиком непрочитанных.
  ```json
  [
    {
      "id": "c-alex-chen",
      "displayName": "Alex Chen",
      "avatarInitials": "AC",
      "avatarColor": "#4FA8E8",
      "isOnline": true,
      "previewText": "See you tomorrow!",
      "lastMessageTime": "11:20",
      "unreadCount": 2,
      "isMuted": false,
      "isPinned": true
    }
  ]
  ```

#### `GET /api/v1/chats/{chatId}/messages?limit=50&before={messageId}`
- **Response 200 OK:** Пагинация истории сообщений для выбранного чата.
  ```json
  [
    {
      "id": "m-101",
      "chatId": "c-alex-chen",
      "senderId": "u-alex-chen",
      "body": "Hello!",
      "timestamp": "10:40",
      "isRead": true
    }
  ]
  ```

#### `POST /api/v1/chats/{chatId}/messages`
- **Request:**
  ```json
  {
    "body": "Thanks, received!"
  }
  ```
- **Response 201 Created:** Возвращает сохранённое сообщение с присвоенным серверным ID и точным серверным временем.

#### `POST /api/v1/chats/{chatId}/read`
- **Request:** `{ "lastReadMessageId": "m-105" }`
- **Response 204 No Content:** Помечает сообщения как прочитанные и сбрасывает счётчик.

#### `POST /api/v1/chats` (Создание диалога)
- **Request:**
  ```json
  {
    "targetUserId": "u-maya-lin",
    "displayName": "Maya Lin",
    "avatarColor": "#F07FB0"
  }
  ```
- **Response 201 Created:** Модель созданного объекта `Chat`.

#### `PATCH /api/v1/chats/{chatId}/settings`
- **Request:**
  ```json
  {
    "isMuted": true,
    "isPinned": false
  }
  ```
- **Response 200 OK:** Обновлённые настройки диалога.

#### `DELETE /api/v1/chats/{chatId}`
- **Response 204 No Content:** Удаление или архивирование диалога.

---

### 4.3. Настройки и профиль

#### `GET /api/v1/users/me/settings`
- **Response 200 OK:** Модель `AppSettings`.

#### `PUT /api/v1/users/me/settings`
- **Request:** Модель `AppSettings`.
- **Response 200 OK:** Сохранение настроек в облаке (синхронизация между устройствами).

---

## 5. Спецификация Real-Time (SignalR / WebSockets)

Для мгновенной доставки сообщений, индикаторов набора текста, статусов «в сети» и сигналинга звонков рекомендуется использовать **SignalR Hub** (маршрут `/hubs/chat`).

### 5.1. События, отправляемые сервером клиенту (Server → Client)

| Имя события | Полезная нагрузка (Payload) | Описание |
|---|---|---|
| `ReceiveMessage` | `MessageDto message` | Новое входящее/исходящее сообщение. Клиент добавляет его в `chat.Messages`, обновляет превью и воспроизводит звук Aero. |
| `MessageRead` | `{ string chatId, string messageId }` | Уведомление о прочтении: клиент меняет `IsRead = true` (появляется двойная галочка). |
| `UserPresenceChanged` | `{ string userId, bool isOnline }` | Смена статуса контакта (зелёная глянцевая точка на аватаре). |
| `UserTyping` | `{ string chatId, string userId }` | Собеседник набирает сообщение. |
| `ChatUpdated` | `ChatDto chat` | Создан новый чат или изменились настройки (mute/pin). |
| `IncomingCall` | `CallOfferDto callOffer` | Входящий звонок: клиент открывает панель звонка в состоянии `Ringing`. |
| `CallAnswered` | `{ string callId }` | Собеседник поднял трубку: перевод `CallSession` в `Connected`. |
| `CallEnded` | `{ string callId, string reason }` | Собеседник завершил вызов: перевод `CallSession` в `Ended`. |
| `ReceiveIceCandidate` | `{ string callId, object candidate }` | WebRTC ICE Candidate для соединения P2P. |
| `ReceiveSdpAnswer` | `{ string callId, string sdp }` | WebRTC SDP Answer. |

### 5.2. Методы, вызываемые клиентом на хабе (Client → Server)

```csharp
// Подключение к комнате чата
await hub.InvokeAsync("JoinChat", chatId);

// Отправка индикатора набора текста
await hub.InvokeAsync("SendTyping", chatId);

// Подтверждение прочтения сообщения
await hub.InvokeAsync("MarkMessageAsRead", chatId, messageId);

// Сигналинг звонков WebRTC
await hub.InvokeAsync("StartCallOffer", targetUserId, callType, sdpOffer);
await hub.InvokeAsync("AnswerCallOffer", callId, sdpAnswer);
await hub.InvokeAsync("SendCandidate", callId, candidate);
await hub.InvokeAsync("EndCall", callId);
```

---

## 6. Пошаговый план внедрения в клиент

Ниже приведена практическая инструкция по замене моковых классов на боевые в коде клиента.

### Шаг 1: Добавление NuGet-пакетов
В проект `AeroChat.csproj` добавляются официальные клиентские библиотеки:
```xml
<PackageReference Include="Microsoft.AspNetCore.SignalR.Client" Version="9.0.0" />
<PackageReference Include="System.Net.Http.Json" Version="9.0.0" />
```

### Шаг 2: Реализация `RemoteAuthService`
Создать файл `AeroChat/Services/Remote/RemoteAuthService.cs`, реализующий `IAuthService`:
```csharp
public class RemoteAuthService : IAuthService
{
    private readonly HttpClient _http;
    public User? CurrentUser { get; private set; }
    public bool IsAuthenticated => CurrentUser is not null;
    public event EventHandler<User?>? AuthStateChanged;

    public async Task<bool> LoginAsync(string usernameOrEmail, string password, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync("/api/v1/auth/login", new { usernameOrEmail, password }, ct);
        if (!response.IsSuccessStatusCode) return false;

        var result = await response.Content.ReadFromJsonAsync<LoginResponseDto>(cancellationToken: ct);
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", result.AccessToken);
        
        CurrentUser = MapToUser(result.User);
        AuthStateChanged?.Invoke(this, CurrentUser);
        return true;
    }
    // ... Реализация RegisterAsync, LogoutAsync, токенов
}
```

### Шаг 3: Реализация `SignalRChatService` с потокобезопасностью UI
> **КРИТИЧЕСКИ ВАЖНО ДЛЯ AVALONIA:** Любое изменение коллекций `ObservableCollection<Chat>` и `chat.Messages` при получении события из фонового сокета SignalR должно быть маршалировано в главный поток интерфейса через `Dispatcher.UIThread.Post(...)`!

```csharp
public class SignalRChatService : IChatService
{
    private readonly HubConnection _hub;
    private readonly HttpClient _http;
    public ObservableCollection<Chat> Chats { get; } = new();

    public SignalRChatService(HubConnection hub, HttpClient http)
    {
        _hub = hub;
        _http = http;

        _hub.On<MessageDto>("ReceiveMessage", (dto) =>
        {
            // Переключение в UI поток Avalonia:
            Dispatcher.UIThread.Post(() =>
            {
                var chat = GetChat(dto.ChatId);
                if (chat != null)
                {
                    var msg = new Message(dto.Body, dto.Timestamp, isOutgoing: false, isRead: false);
                    chat.Messages.Add(msg);
                    chat.PreviewText = dto.Body;
                    chat.LastMessageTime = dto.Timestamp;
                    chat.UnreadCount++;
                }
            });
        });
    }

    public async Task<Message> SendMessageAsync(string chatId, string body, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync($"/api/v1/chats/{chatId}/messages", new { body }, ct);
        var dto = await response.Content.ReadFromJsonAsync<MessageDto>(cancellationToken: ct);

        var msg = new Message(dto.Body, dto.Timestamp, isOutgoing: true, isRead: false);
        var chat = GetChat(chatId);
        chat?.Messages.Add(msg);
        return msg;
    }
    // ... Реализация остальных методов IChatService
}
```

### Шаг 4: Подключение в `App.axaml.cs`
В [`App.axaml.cs`]настраивается создание зависимостей:
```csharp
public override void OnFrameworkInitializationCompleted()
{
    if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
    {
        var httpClient = new HttpClient { BaseAddress = new Uri("https://api.aero.chat") };
        var hubConnection = new HubConnectionBuilder()
            .WithUrl("https://api.aero.chat/hubs/chat")
            .WithAutomaticReconnect()
            .Build();

        var authService = new RemoteAuthService(httpClient);
        var settingsService = new RemoteSettingsService(httpClient, authService);
        var chatService = new SignalRChatService(hubConnection, httpClient);
        var callService = new WebRtcCallService(hubConnection, authService);

        var viewModel = new MainViewModel(chatService, authService, settingsService, callService);

        desktop.MainWindow = new MainWindow
        {
            DataContext = viewModel
        };
    }
    base.OnFrameworkInitializationCompleted();
}
```

---

## 7. Рекомендуемая схема базы данных (PostgreSQL DDL)

Для быстрой разработки бэкенда на PostgreSQL / EF Core рекомендуется следующая реляционная структура:

```sql
-- Пользователи
CREATE TABLE users (
    id VARCHAR(64) PRIMARY KEY,
    username VARCHAR(50) UNIQUE NOT NULL,
    email VARCHAR(100) UNIQUE NOT NULL,
    password_hash VARCHAR(255) NOT NULL,
    display_name VARCHAR(100) NOT NULL,
    avatar_initials VARCHAR(4) NOT NULL,
    avatar_color VARCHAR(16) DEFAULT '#4FA8E8',
    avatar_uri TEXT,
    status_message VARCHAR(255) DEFAULT '',
    is_online BOOLEAN DEFAULT FALSE,
    last_seen_at TIMESTAMP WITH TIME ZONE DEFAULT NOW(),
    created_at TIMESTAMP WITH TIME ZONE DEFAULT NOW()
);

-- Чаты / Диалоги
CREATE TABLE chats (
    id VARCHAR(64) PRIMARY KEY,
    is_group BOOLEAN DEFAULT FALSE,
    title VARCHAR(100),
    avatar_color VARCHAR(16),
    created_at TIMESTAMP WITH TIME ZONE DEFAULT NOW()
);

-- Участники чатов
CREATE TABLE chat_participants (
    chat_id VARCHAR(64) REFERENCES chats(id) ON DELETE CASCADE,
    user_id VARCHAR(64) REFERENCES users(id) ON DELETE CASCADE,
    is_muted BOOLEAN DEFAULT FALSE,
    is_pinned BOOLEAN DEFAULT FALSE,
    unread_count INT DEFAULT 0,
    joined_at TIMESTAMP WITH TIME ZONE DEFAULT NOW(),
    PRIMARY KEY (chat_id, user_id)
);

-- Сообщения
CREATE TABLE messages (
    id VARCHAR(64) PRIMARY KEY,
    chat_id VARCHAR(64) REFERENCES chats(id) ON DELETE CASCADE,
    sender_id VARCHAR(64) REFERENCES users(id) ON DELETE SET NULL,
    body TEXT NOT NULL,
    is_read BOOLEAN DEFAULT FALSE,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT NOW()
);

-- Настройки пользователя
CREATE TABLE user_settings (
    user_id VARCHAR(64) PRIMARY KEY REFERENCES users(id) ON DELETE CASCADE,
    sound_volume DOUBLE PRECISION DEFAULT 80.0,
    play_sound_on_message BOOLEAN DEFAULT TRUE,
    show_desktop_notifications BOOLEAN DEFAULT TRUE,
    enable_aero_glass BOOLEAN DEFAULT TRUE,
    theme_name VARCHAR(50) DEFAULT 'Aero Royale',
    start_minimized BOOLEAN DEFAULT FALSE,
    show_online_status BOOLEAN DEFAULT TRUE,
    updated_at TIMESTAMP WITH TIME ZONE DEFAULT NOW()
);

-- Журнал звонков
CREATE TABLE call_records (
    id VARCHAR(64) PRIMARY KEY,
    caller_id VARCHAR(64) REFERENCES users(id),
    callee_id VARCHAR(64) REFERENCES users(id),
    call_type VARCHAR(16) NOT NULL, -- 'Audio', 'Video'
    direction VARCHAR(16) NOT NULL, -- 'Incoming', 'Outgoing', 'Missed'
    started_at TIMESTAMP WITH TIME ZONE DEFAULT NOW(),
    duration_seconds INT DEFAULT 0
);

-- Индексы для ускорения поиска
CREATE INDEX idx_messages_chat_id_created_at ON messages(chat_id, created_at DESC);
CREATE INDEX idx_chat_participants_user_id ON chat_participants(user_id);
```

---

## 8. Чеклист готовности бэкенда к сдаче

- [ ] **JWT Авторизация:** Выдача `access_token` (время жизни 15-60 минут) и `refresh_token` с ротацией.
- [ ] **Эндпоинты чатов:** Полный набор CRUD для диалогов и истории сообщений с пагинацией (`limit`, `offset`/`cursor`).
- [ ] **SignalR Hub:**
  - [ ] Авторизация через QueryString (`?access_token=...`) для WebSockets.
  - [ ] Трансляция `ReceiveMessage` всем участникам чата.
  - [ ] Обработка событий `UserPresenceChanged` при подключении/отключении сокета.
  - [ ] Трансляция `MessageRead` для отрисовки двойных галочек.
- [ ] **WebRTC Signaling:** Пересылка сообщений `Offer`, `Answer`, `IceCandidate` между участниками вызова.
- [ ] **OAuth 2.0:** Обработка callback-кодов для Google, GitHub, LinkedIn с привязкой или автоматическим созданием аккаунта.
- [ ] **CORS / Network:** Разрешены заголовки для настольного клиента, настроен WSS (WebSocket Secure).
