# AeroChat — Архитектура проекта

> Документ описывает текущее состояние кодовой базы: стек, структуру файлов, поток данных MVVM, расположение моковых данных и порядок подключения реального бэкенда.
>
> **Стек:** Avalonia UI **11.2.0**, .NET **10** (`net10.0`), CommunityToolkit.Mvvm **8.4.2**, C# с nullable-контекстом.
> **Стиль:** Frutiger Aero / Windows XP Luna — стеклянные панели, «желейные» кнопки, глянцевые пузыри, фон Bliss.
> **Точка входа:** `AeroChat/Program.cs`.

---

## 1. 📂 Карта проекта

### 1.1. Дерево каталогов

```text
AeroChat V2/
├── AEROCHAT_SPEC.md              # Исходное дизайн-задание (спецификация UI)
├── ARCHITECTURE.md               # Этот документ
├── aero-headless.png             # Артефакт проверки рендера (не часть приложения)
├── shot-*.png                    # Скриншоты сценариев проверки (не часть приложения)
└── AeroChat/                     # Корень приложения
    ├── AeroChat.csproj           # Проект, версии пакетов, встраивание Assets
    ├── Program.cs                # Точка входа, конфигурация Avalonia
    ├── App.axaml                 # Ресурсы приложения + подключение темы
    ├── App.axaml.cs              # Composition root: сервис → ViewModel → Window
    ├── app.manifest              # Манифест Windows (DPI, ОС)
    ├── Assets/
    │   ├── bliss.jpg             # Фон чата (стилизованный Bliss)
    │   ├── chat-baclground.jpg   # Копия фона под именем из спецификации
    │   ├── avalonia-logo.ico     # Иконка приложения
    │   └── Fonts/
    │       ├── OpenSans-Regular.ttf
    │       ├── OpenSans-SemiBold.ttf
    │       ├── OpenSans-Bold.ttf
    │       └── OpenSans-Italic.ttf
    ├── Converters/
    │   ├── HexToBrushConverter.cs       # HEX → глянцевый градиент аватара
    │   └── CountToBoolConverter.cs      # int > 0 → видимость бейджа
    ├── Models/
    │   ├── User.cs               # Пользователь
    │   ├── Chat.cs               # Диалог + коллекция сообщений
    │   └── Message.cs            # Одно сообщение
    ├── Services/
    │   ├── IChatService.cs       # Контракт слоя данных
    │   └── MockChatService.cs    # In-memory реализация + все демо-данные
    ├── Styles/
    │   └── AeroTheme.axaml       # Палитра, градиенты, иконки, все стили контролов
    ├── ViewModels/
    │   └── MainViewModel.cs      # Единственная ViewModel: состояние + команды
    └── Views/
        ├── MainWindow.axaml      # Весь интерфейс: titlebar, nav, список, чат, composer
        └── MainWindow.axaml.cs   # Кастомный chrome, resize, Enter-to-send, автоскролл
```

### 1.2. Назначение файлов

| Файл | Назначение | Ключевые строки |
|---|---|---|
| `AeroChat/AeroChat.csproj` | `WinExe`, `net10.0`, пакеты Avalonia/CommunityToolkit, `<AvaloniaResource Include="Assets\**" />` — все ассеты встраиваются в сборку | 3–22 |
| `Program.cs` | `Main` → `BuildAvaloniaApp().StartWithClassicDesktopLifetime(args)`; `UsePlatformDetect()` + `LogToTrace()` | 8–14 |
| `App.axaml` | Светлая тема Fluent, переопределение ресурсов `TextBox`, подключение `AeroTheme.axaml` | 6–16 |
| `App.axaml.cs` | Создаёт `MockChatService`, `MainViewModel`, синхронно инициализирует его и назначает `MainWindow.DataContext` | 17–35 |
| `Models/User.cs` | Наблюдаемая модель человека: `Id`, `DisplayName`, `AvatarInitials`, `AvatarColor`, `IsOnline`, `AvatarUri` | 8–29 |
| `Models/Message.cs` | Наблюдаемая модель сообщения: `Body`, `Timestamp`, `IsOutgoing`, `IsRead`, вычисляемое `ShowReadReceipt` | 8–43 |
| `Models/Chat.cs` | Наблюдаемый диалог: данные шапки/превью + `ObservableCollection<Message> Messages` | 9–38 |
| `Services/IChatService.cs` | Контракт данных: `Chats`, `GetChatsAsync`, `SendMessageAsync`, `MarkAsRead`, `GetChat` | 10–26 |
| `Services/MockChatService.cs` | Реализация контракта в памяти; сидирует 7 диалогов и сообщения | 10–170 |
| `ViewModels/MainViewModel.cs` | Состояние экрана (вкладка, выбранный чат, поиск, текст), фильтрация, команды, toast | 18–259 |
| `Views/MainWindow.axaml` | Дерево визуалов и шаблоны `ChatItemTemplate`, `MessageTemplate` | 1–764 |
| `Views/MainWindow.axaml.cs` | Перетаскивание/ресайз окна, кнопки caption, Enter-to-send, прокрутка вниз | 11–207 |
| `Styles/AeroTheme.axaml` | Токены палитры, градиенты, StreamGeometry-иконки, стили `Button.jelly`, `Button.nav`, `TextBox.search/composer`, `ListBox.chatList`, `Border.bubble` | 1–487 |
| `Converters/HexToBrushConverter.cs` | Строит вертикальный градиент (light → base → dark) из HEX-строки; при ошибке — `#4FA8E8` | 11–55 |
| `Converters/CountToBoolConverter.cs` | Возвращает `true`, если счётчик > 0 — используется для непрочитанных | 7–14 |

### 1.3. Подробно по папкам

#### `Models/`
Тонкие наблюдаемые модели (`ObservableObject` из CommunityToolkit). Сеттеры генерируются source generator'ом из `[ObservableProperty]`, поэтому UI обновляется автоматически при изменении любого поля.

- **`User`** — справочная сущность. В текущем UI напрямую не отображается: `MockChatService` копирует её поля в `Chat` при создании диалога. `AvatarUri` зарезервирован под реальные изображения, но пока не используется.
- **`Message`** — одно сообщение. `IsOutgoing` управляет выравниванием и стилем пузыря, `IsRead` — галочками. `ShowReadReceipt` вычисляется как `IsOutgoing && IsRead` и уведомляет UI через `[NotifyPropertyChangedFor]`.
- **`Chat`** — диалог: отображаемое имя, инициалы, цвет аватара, онлайн-статус, превью последнего сообщения, время, счётчик непрочитанных и `ObservableCollection<Message>`. Именно `Messages` привязана к `ItemsControl` в чате.

#### `Services/`
- **`IChatService`** — единственная граница между UI и данными. ViewModel знает только этот интерфейс, поэтому бэкенд подключается без правок XAML.
- **`MockChatService`** — хранит всё в `ObservableCollection<Chat>`. `GetChatsAsync` возвращает снимок списка, `SendMessageAsync` создаёт исходящее сообщение, добавляет его в `chat.Messages` и обновляет превью/время/непрочитанные, `MarkAsRead` сбрасывает счётчик, `GetChat` ищет по `Id`. Данные сидируются в конструкторе через `Seed()`.

#### `ViewModels/`
- **`MainViewModel`** — центральная точка состояния. Содержит:
  - `Chats` — полный список из сервиса;
  - `VisibleChats` — отфильтрованный список для `ListBox`;
  - `ActiveTab`, `SelectedChat`, `SearchText`, `MessageText`, `ToastMessage`, `IsToastVisible`;
  - вычисляемые `IsChatsTab/IsCallsTab/IsContactsTab/IsSettingsTab`, `HasSelectedChat`, `HasVisibleChats`, `ChatCountLabel`, `ActiveTabTitle`;
  - команды `SendMessageCommand`, `InsertEmojiCommand`, `SelectChatCommand`, `ShowChatsCommand`, `ShowCallsCommand`, `ShowContactsCommand`, `ShowSettingsCommand`, `StartCallCommand`, `StartVideoCallCommand`, `OpenConversationMenuCommand`;
  - событие `ScrollToBottomRequested`, на которое подписано окно.

#### `Views/`
- **`MainWindow.axaml`** — одно окно без системных декораций (`SystemDecorations="None"`, прозрачный фон, скруглённая рамка 12 px). Содержит:
  - `ChatItemTemplate` (строки 23–98): аватар с бликом и онлайн-точкой, имя, время, превью, бейдж непрочитанных;
  - `MessageTemplate` (101–136): пузырь с глянцевым оверлеем, текст, время и двойная галочка;
  - titlebar 32 px (151–242);
  - основной shell `Grid ColumnDefinitions="64,280,*"` (245);
  - nav rail 64 px (247–325);
  - список чатов 280 px с поиском и empty-state (327–379);
  - панель чата: шапка 65 px, канвас с Bliss, composer 65 px (381–638);
  - заглушка вкладок Calls/Contacts/Settings (642–699);
  - 8 невидимых resize-хэндлов (701–763).
- **`MainWindow.axaml.cs`** — вся «нативная» логика окна: `BeginMoveDrag`, `BeginResizeDrag`, кастомные кнопки minimize/maximize/close, двойной клик по titlebar, обновление скруглений при максимизации, `Enter` в composer, отложенный `ScrollToEnd()`.

#### `Styles/`
`AeroTheme.axaml` — единый источник визуальных токенов:
- ресурсы палитры (`TextPrimaryBrush`, `TextSecondaryBrush`, `OnlineBrush`, `GlassBorderBrush`, `SelectedChatBrush` и т. д.);
- градиенты (`TitleBarBrush`, `NavBrush`, `GreenJellyBrush`, `BlueJellyBrush`, `RedJellyBrush`, `IncomingBubbleBrush`, `OutgoingBubbleBrush`, `ChatListBrush`, `ChatHeaderBrush`, `InputBarBrush`, `UnreadBadgeBrush`);
- иконки в виде `StreamGeometry` (`IconChat`, `IconPhone`, `IconSend`, `IconCheckDouble` и др.);
- стили: `Button.jelly` (+ `green/blue/red/glass/win`), `Button.nav` (+ `.active`), `TextBox.search`, `TextBox.composer`, `ListBox.chatList`, `Border.bubble` (+ `.outgoing`), скроллбар, tooltip.

#### `Assets/`
- `bliss.jpg` — фон канваса сообщений и заглушки вкладок. Подключён как `avares://AeroChat/Assets/bliss.jpg`.
- `chat-baclground.jpg` — побайтовая копия `bliss.jpg` под именем из `AEROCHAT_SPEC.md` (сохранена для совместимости со спецификацией).
- `Fonts/*.ttf` — Open Sans; подключается как `avares://AeroChat/Assets/Fonts#Open Sans`.
- `avalonia-logo.ico` — иконка окна/приложения.

> Все файлы из `Assets/` попадают в сборку благодаря `<AvaloniaResource Include="Assets\**" />` в `.csproj`. Добавлять новые изображения/шрифты достаточно в эту папку — отдельная регистрация не нужна.

---

## 2. 🧠 Логика работы (MVVM)

### 2.1. Схема слоёв

```text
Program.Main
   │
   ▼
App.OnFrameworkInitializationCompleted
   │  new MockChatService()
   │  new MainViewModel(service)
   │  viewModel.InitializeAsync().GetAwaiter().GetResult()
   ▼
MainWindow { DataContext = viewModel }
   │
   ├── XAML: Binding / Command ──────────────► MainViewModel
   │                                              │
   │                                              ▼
   │                                        IChatService
   │                                              │
   │                                              ▼
   │                                        MockChatService
   │                                        (ObservableCollection)
   ▼
UI обновляется через INotifyPropertyChanged / INotifyCollectionChanged
```

### 2.2. Запуск приложения

1. `Program.Main` (строки 8–9) вызывает `BuildAvaloniaApp().StartWithClassicDesktopLifetime(args)`.
2. `BuildAvaloniaApp` (11–14) конфигурирует `App`, включает автоопределение платформы и трассировку.
3. Avalonia загружает `App.axaml`: тема Fluent + `AeroTheme.axaml` (строки 13–16).
4. `App.OnFrameworkInitializationCompleted` (17–35):
   - создаёт `MockChatService`;
   - создаёт `MainViewModel(chatService)`;
   - **синхронно** вызывает `InitializeAsync()` — мок отвечает сразу, поэтому окно открывается уже заполненным;
   - назначает `desktop.MainWindow = new MainWindow { DataContext = viewModel }`.
5. `MainWindow` в `Loaded` (code-behind, 33–38) обновляет визуал состояния окна и прокручивает сообщения вниз.

### 2.3. Как данные попадают в интерфейс

`MainViewModel.InitializeAsync()` (78–100):

1. Защита от повторной инициализации (`_initialized`).
2. `await _chatService.GetChatsAsync()` — сервис возвращает `IReadOnlyList<Chat>`.
3. `Chats.Clear()` и добавление каждого чата в `ObservableCollection<Chat> Chats`.
4. `ApplyFilter()` заполняет `VisibleChats` (при пустом поиске — все чаты).
5. `SelectedChat = Chats.FirstOrDefault(c => c.DisplayName == "Alex Chen") ?? Chats.FirstOrDefault()` — по умолчанию открыт Alex Chen.

Привязки в `MainWindow.axaml`:

| UI-элемент | Строка | Привязка |
|---|---|---|
| Список диалогов | 352 | `ItemsSource="{Binding VisibleChats}"` |
| Выбранный диалог | 353 | `SelectedItem="{Binding SelectedChat, Mode=TwoWay}"` |
| Строка диалога | 23–98 | `DisplayName`, `PreviewText`, `LastMessageTime`, `UnreadCount`, `AvatarInitials`, `AvatarColor`, `IsOnline` |
| Заголовок и статус | 409–435 | `SelectedChat.AvatarInitials`, `SelectedChat.DisplayName`, `SelectedChat.IsOnline` |
| Лента сообщений | 550 | `ItemsSource="{Binding SelectedChat.Messages}"` |
| Пузырь | 101–136 | `Body`, `Timestamp`, `IsOutgoing`, `ShowReadReceipt` |
| Поиск | 337 | `Text="{Binding SearchText, Mode=TwoWay}"` |
| Поле ввода | 599 | `Text="{Binding MessageText, Mode=TwoWay}"` |
| Кнопка Send | 623 | `Command="{Binding SendMessageCommand}"` |
| Смайлик | 609 | `Command="{Binding InsertEmojiCommand}"` |
| Вкладки nav | 259/274/289/304 | `ShowChatsCommand`, `ShowCallsCommand`, `ShowContactsCommand`, `ShowSettingsCommand` |
| Кнопки звонка | 468/487/507 | `StartCallCommand`, `StartVideoCallCommand`, `OpenConversationMenuCommand` |

Благодаря `ObservableObject` и `ObservableCollection` изменения моделей и списков отражаются в UI без ручного обновления.

### 2.4. Отправка сообщения

Последовательность:

1. Пользователь вводит текст → `TextBox.Text` (599) пишет в `MainViewModel.MessageText` (TwoWay).
2. `OnMessageTextChanged` (104) вызывает `SendMessageCommand.NotifyCanExecuteChanged()`.
3. `CanSendMessage()` (154–155) разрешает команду только если чат выбран и текст не пустой/не whitespace.
4. Отправка возможна двумя путями:
   - кнопка **Send** (623) → `SendMessageCommand`;
   - клавиша **Enter** в composer → `OnMessageKeyDown` в `MainWindow.axaml.cs` (194–206) → `SendMessageCommand.Execute(null)`.
5. `SendMessageAsync()` в VM (132–152):
   - берёт `SelectedChat`, обрезает текст (`Trim()`), проверяет на пустоту;
   - **сразу очищает** `MessageText` (поле ввода визуально пустеет);
   - вызывает `await _chatService.SendMessageAsync(chat.Id, body)`;
   - уведомляет `ChatCountLabel` и вызывает `ScrollToBottomRequested`.
6. `MockChatService.SendMessageAsync` (30–57):
   - находит чат по `Id`, валидирует текст;
   - создаёт `Message { Body, Timestamp = DateTime.Now.ToString("HH:mm"), IsOutgoing = true, IsRead = true }`;
   - добавляет его в `chat.Messages` (коллекция наблюдаемая — пузырь появляется сразу);
   - обновляет `PreviewText`, `LastMessageTime`, сбрасывает `UnreadCount = 0`.
7. Окно ловит `ScrollToBottomRequested` (подписка в `OnDataContextChanged`, 64–79) → `ScrollMessagesToEnd()` (83–97): через `Dispatcher.UIThread.Post(..., DispatcherPriority.Background)` вызывает `UpdateLayout()` и `ScrollToEnd()`.

> **Важно для бэкенда:** ViewModel **не добавляет сообщение в коллекцию сам**. Это обязанность реализации `IChatService.SendMessageAsync`. Если реальный сервис просто отправит HTTP-запрос и ничего не добавит в `chat.Messages`, сообщение не появится в UI.

### 2.5. Переключение между чатами

1. Клик по строке в `ListBox` меняет `SelectedItem`, TwoWay-привязка (353) пишет в `SelectedChat`.
2. `OnSelectedChatChanged` (106–121):
   - вызывает `_chatService.MarkAsRead(value.Id)` — счётчик непрочитанных сбрасывается;
   - если активна не вкладка Chats, принудительно переключает на `NavigationTab.Chats`;
   - уведомляет `HasSelectedChat`, пересчитывает доступность Send;
   - вызывает `ScrollToBottomRequested` — новый диалог открывается на последнем сообщении.
3. Шапка чата и `ItemsControl` автоматически перерисовываются, потому что обе привязки идут через `SelectedChat`.

`SelectChatCommand` (163–170) существует для сценариев, где чат выбирают не через `ListBox` (например, из будущего списка контактов).

### 2.6. Поиск

- `OnSearchTextChanged` (102) → `ApplyFilter()` (214–249).
- Фильтр регистронезависимый, ищет по `DisplayName` **и** `PreviewText`.
- `VisibleChats` пересобирается; `ListBox` обновляется.
- Логика выбора: если текущий чат остался в результатах — он сохраняется; иначе выбирается первый результат; если результатов нет — текущий чат остаётся открытым (чтобы не показывать пустую панель).
- `HasVisibleChats` (70) управляет empty-state «No conversations found» (строки 357–378 в XAML).
- `ChatCountLabel` (72–74) показывает «1 conversation» / «N conversations».

### 2.7. Навигация и обратная связь

- Четыре команды `ShowChats/ShowCalls/ShowContacts/ShowSettings` меняют `ActiveTab`.
- `OnActiveTabChanged` (123–130) уведомляет все вычисляемые `Is*Tab` и `ActiveTabTitle`.
- Панель чата видна при `IsChatsTab` (XAML 384); для остальных вкладок показывается стеклянная заглушка с названием вкладки и кнопкой «Back to chats» (640–699).
- `StartCall`, `StartVideoCall`, `OpenConversationMenu` вызывают `ShowToast` (251–258): текст попадает в `ToastMessage`, `IsToastVisible = true`, `DispatcherTimer` на 2,8 с скрывает его. Toast отрисован поверх канваса (561–585).

### 2.8. Кастомное окно

`MainWindow.axaml.cs`:

- `SystemDecorations="None"` + `TransparencyLevelHint="Transparent"` + внешний `Margin="14"` создают эффект «парящего» окна со скруглением 12 px.
- Перетаскивание: `OnTitleBarPointerPressed` (124–144) — `BeginMoveDrag`, двойной клик — `ToggleMaximize`. Клики по кнопкам игнорируются (проверка предка `Button`).
- Ресайз: 8 прозрачных `Border` с `Tag` (`Top`, `BottomLeft`, …) → `OnResizeHandlePressed` (146–170) → `BeginResizeDrag`.
- Кнопки: minimize (172), maximize/restore (177), close (182).
- При максимизации `UpdateWindowStateVisuals` (99–122) убирает внешний отступ и скругление, переключает иконку maximize/restore.
- `OnMessageKeyDown` (194–206) — Enter отправляет сообщение только если команда доступна; `AcceptsReturn="False"` у composer.

> В `MainWindow.axaml.cs` остаётся отладочный хук `TrySaveVerificationScreenshot()` (37, 40–62). Он срабатывает только при заданной переменной окружения `AEROCHAT_SCREENSHOT` и в обычном запуске ничего не делает.

---

## 3. 👥 Где живут моковые пользователи

Все демо-данные находятся в одном файле: **`AeroChat/Services/MockChatService.cs`**.

### 3.1. Пользователи

**Строки 73–82** — массив `users`:

| Строка | Переменная | Имя | Инициалы | Цвет | Онлайн | Диалог / unread |
|---|---|---|---|---|---|---|
| 75 | `users[0]` | Alex Chen | AC | `#4FA8E8` | да | `chat-alex`, 0 |
| 76 | `users[1]` | Maya | MA | `#F07FB0` | да | `chat-maya`, 2 |
| 77 | `users[2]` | Jordan | JO | `#E8A93C` | нет | `chat-jordan`, 0 |
| 78 | `users[3]` | Taylor | TA | `#63C46B` | да | `chat-taylor`, 1 |
| 79 | `users[4]` | Riley | RI | `#8A7BE8` | нет | `chat-riley`, 0 |
| 80 | `users[5]` | Casey | CA | `#F07A4F` | да | `chat-casey`, 3 |
| 81 | `users[6]` | Sam | SA | `#37BDB4` | да | `chat-sam`, 0 |

Палитра цветов задана в **строках 12–15** (`AvatarPalette`). Порядок цветов: голубой, розовый, янтарный, зелёный, фиолетовый, оранжевый, бирюзовый.

### 3.2. Диалоги и сообщения

| Диалог | Строки | Превью / время | Сообщения |
|---|---|---|---|
| Alex Chen | 84–91 | `Perfect — thanks! ☀️`, `09:18` | 5 (3 входящих, 2 исходящих) |
| Maya | 93–100 | `I'll grab the corner table by the window.`, `08:54` | 5 |
| Jordan | 102–108 | `Sent you the mix — track 4 is my favorite.`, `18:31` | 4 |
| Taylor | 110–116 | `Also — brunch on Sunday?`, `Yesterday` | 4 |
| Riley | 118–124 | `Works for me — 9:30?`, `Tue` | 4 |
| Casey | 126–132 | `That plugin is exactly what we needed 🎧`, `Mon` | 4 |
| Sam | 134–140 | `Thursday works for me.`, `Mon` | 4 |

Тексты сообщений — это аргументы `In(...)` / `Out(...)` внутри `BuildChat(...)`:

- `In("текст", "ЧЧ:мм")` — входящее, `IsRead = false` (хелпер, строки 165–166);
- `Out("текст", "ЧЧ:мм")` — исходящее, `IsRead = true` (168–169).

`BuildChat` (**143–163**) копирует поля `User` в `Chat`:

```csharp
new Chat
{
    Id = id,
    DisplayName = user.DisplayName,
    AvatarInitials = user.AvatarInitials,
    AvatarColor = user.AvatarColor,
    IsOnline = user.IsOnline,
    UnreadCount = unread,
    PreviewText = preview,
    LastMessageTime = time,
    Messages = new ObservableCollection<Message>(messages)
};
```

> `User` и `Chat` — разные объекты. Если изменить имя только в массиве `users`, но не пересоздать `Chat`, список и шапка останутся прежними. В моке связь односторонняя и одноразовая (при сидировании).

### 3.3. Как добавить нового пользователя

1. Добавьте элемент в массив `users` (73–82), например:

   ```csharp
   new User
   {
       Id = "u-nina",
       DisplayName = "Nina",
       AvatarInitials = "NI",
       AvatarColor = AvatarPalette[2], // или свой HEX
       IsOnline = true
   }
   ```

2. Добавьте диалог в `Seed()` после существующих `Chats.Add(...)` (например, после строки 140):

   ```csharp
   Chats.Add(BuildChat(
       users[7], "chat-nina", unread: 1,
       preview: "See you at the studio!", time: "10:02",
       In("Are you free for a quick call?", "09:58"),
       Out("Give me ten minutes.", "10:00"),
       In("See you at the studio!", "10:02")));
   ```

3. Перезапустите приложение. Новый диалог появится в списке; порядок — порядок вызовов `Chats.Add`.

### 3.4. Как изменить аватар

Сейчас аватар — это инициалы на градиенте, построенном из `AvatarColor`:

- `Chat.AvatarColor` → `HexToBrushConverter` (`Converters/HexToBrushConverter.cs`, 15–41);
- разметка аватара: `MainWindow.axaml`, строки 27–50 (кружок, блик, инициалы, онлайн-точка);
- шапка чата: строки 394–425.

Чтобы использовать реальную фотографию:

1. Положите файл в `AeroChat/Assets/` (например, `nina.jpg`) — он автоматически попадёт в `AvaloniaResource`.
2. Добавьте в `Chat` (или используйте уже существующий `User.AvatarUri`) свойство `AvatarUri`.
3. В `ChatItemTemplate` замените внутренний `TextBlock` с инициалами на `Image` с `Source="{Binding AvatarUri}"` и `Stretch="UniformToFill"`, оставив внешний `Border` для обрезки по кругу (`ClipToBounds`/`CornerRadius`).
4. Для шапки чата повторите то же в строках 394–425.

### 3.5. Быстрые правки контента

| Что изменить | Где |
|---|---|
| Имя, инициалы, цвет, онлайн-статус | `MockChatService.cs`, 73–82 |
| Текст сообщений и время | `MockChatService.cs`, 84–140 |
| Превью в списке | параметр `preview:` в `BuildChat(...)` |
| Время в списке | параметр `time:` в `BuildChat(...)` |
| Количество непрочитанных | параметр `unread:` в `BuildChat(...)` |
| Стартовый чат | `MainViewModel.cs`, 98 (сейчас `"Alex Chen"`) |
| Фон чата | `Assets/bliss.jpg` (и копия `chat-baclground.jpg`) |

---

## 4. 🔌 Инструкция для бэкенд-разработчиков

### 4.1. Что нужно реализовать

Единственный контракт — **`AeroChat/Services/IChatService.cs`**:

```csharp
public interface IChatService
{
    ObservableCollection<Chat> Chats { get; }
    Task<IReadOnlyList<Chat>> GetChatsAsync(CancellationToken cancellationToken = default);
    Task<Message> SendMessageAsync(string chatId, string body, CancellationToken cancellationToken = default);
    void MarkAsRead(string chatId);
    Chat? GetChat(string chatId);
}
```

| Метод | Ожидаемое поведение | Кто вызывает |
|---|---|---|
| `Chats` | Живая коллекция диалогов. Должна содержать те же экземпляры `Chat`, что возвращает `GetChatsAsync` | Зарезервировано под realtime; текущая VM читает результат `GetChatsAsync` |
| `GetChatsAsync` | Загрузить список диалогов (с уже заполненными `Messages` или лениво) | `MainViewModel.InitializeAsync` (87) |
| `SendMessageAsync` | **Добавить** `Message` в `chat.Messages`, обновить `PreviewText`, `LastMessageTime`, `UnreadCount`, вернуть сообщение | `MainViewModel.SendMessageAsync` (148) |
| `MarkAsRead` | Сбросить `UnreadCount` у чата | `OnSelectedChatChanged` (110) |
| `GetChat` | Найти чат по `Id` в локальном кэше | Внутренние нужды сервиса / будущие сценарии |

### 4.2. Пошаговое подключение

#### Шаг 1. Создайте `RealChatService`

Файл: `AeroChat/Services/RealChatService.cs`.

```csharp
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Net.Http.Json;
using AeroChat.Models;

namespace AeroChat.Services;

public sealed class RealChatService : IChatService
{
    private readonly HttpClient _http;
    private readonly Dictionary<string, Chat> _byId = new();

    public ObservableCollection<Chat> Chats { get; } = new();

    public RealChatService(HttpClient http)
    {
        _http = http;
    }

    public async Task<IReadOnlyList<Chat>> GetChatsAsync(CancellationToken ct = default)
    {
        var dtos = await _http.GetFromJsonAsync<List<ChatDto>>("/api/chats", ct)
                   ?? new List<ChatDto>();

        Chats.Clear();
        _byId.Clear();

        foreach (var dto in dtos)
        {
            var chat = Map(dto);
            Chats.Add(chat);
            _byId[chat.Id] = chat;
        }

        return Chats.ToList();
    }

    public async Task<Message> SendMessageAsync(
        string chatId, string body, CancellationToken ct = default)
    {
        if (!_byId.TryGetValue(chatId, out var chat))
        {
            throw new InvalidOperationException($"Unknown chat '{chatId}'.");
        }

        var trimmed = body.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Message body cannot be empty.", nameof(body));
        }

        // 1. Отправляем на сервер.
        var response = await _http.PostAsJsonAsync(
            $"/api/chats/{chatId}/messages",
            new { body = trimmed },
            ct);

        response.EnsureSuccessStatusCode();
        var dto = await response.Content.ReadFromJsonAsync<MessageDto>(ct)
                  ?? throw new InvalidOperationException("Empty response.");

        // 2. Обязательно обновляем локальные наблюдаемые модели —
        //    именно они привязаны к UI.
        var message = new Message
        {
            Id = dto.Id,
            Body = dto.Body,
            Timestamp = dto.Timestamp,
            IsOutgoing = true,
            IsRead = dto.IsRead
        };

        chat.Messages.Add(message);
        chat.PreviewText = message.Body;
        chat.LastMessageTime = message.Timestamp;
        chat.UnreadCount = 0;

        return message;
    }

    public void MarkAsRead(string chatId)
    {
        if (_byId.TryGetValue(chatId, out var chat))
        {
            chat.UnreadCount = 0;
        }

        // REST: не блокируем UI. Ошибку логируем.
        _ = _http.PostAsync($"/api/chats/{chatId}/read", null)
                 .ContinueWith(t => { /* log */ }, TaskScheduler.Default);
    }

    public Chat? GetChat(string chatId) =>
        _byId.TryGetValue(chatId, out var chat) ? chat : null;

    private static Chat Map(ChatDto dto) => new()
    {
        Id = dto.Id,
        DisplayName = dto.DisplayName,
        AvatarInitials = dto.AvatarInitials,
        AvatarColor = dto.AvatarColor,
        IsOnline = dto.IsOnline,
        PreviewText = dto.PreviewText,
        LastMessageTime = dto.LastMessageTime,
        UnreadCount = dto.UnreadCount,
        Messages = new ObservableCollection<Message>(
            dto.Messages.Select(m => new Message
            {
                Id = m.Id,
                Body = m.Body,
                Timestamp = m.Timestamp,
                IsOutgoing = m.IsOutgoing,
                IsRead = m.IsRead
            }))
    };
}
```

DTO-типы можно держать рядом (`ChatDto`, `MessageDto`) или в отдельной папке `Contracts/`. Главное — не протаскивать DTO в XAML: UI работает только с `Chat`/`Message`.

#### Шаг 2. Добавьте пакеты (по необходимости)

```bash
cd "AeroChat V2/AeroChat"
dotnet add package Microsoft.Extensions.Http
dotnet add package Microsoft.AspNetCore.SignalR.Client   # если нужен realtime
```

Для DI можно добавить `Microsoft.Extensions.DependencyInjection`, но для одного окна достаточно ручного создания объектов.

#### Шаг 3. Переключите зависимость

**Единственное место**, где выбирается реализация, — `AeroChat/App.axaml.cs`, строки 21–22:

```csharp
// Было:
var chatService = new MockChatService();

// Стало:
var http = new HttpClient { BaseAddress = new Uri("https://api.example.com") };
var chatService = new RealChatService(http);
```

`MainViewModel` и весь XAML остаются без изменений — они видят только `IChatService`.

Если нужен выбор между моком и реальным API (например, по конфигурации):

```csharp
IChatService chatService = Environment.GetEnvironmentVariable("AEROCHAT_API") is { Length: > 0 } api
    ? new RealChatService(new HttpClient { BaseAddress = new Uri(api) })
    : new MockChatService();
```

#### Шаг 4. Настройте базовый адрес и авторизацию

- Базовый URL — в `HttpClient.BaseAddress` (см. выше).
- Токен — через `DefaultRequestHeaders.Authorization` или `DelegatingHandler`.
- Для локальной разработки удобно вынести адрес в переменную окружения или `appsettings.json` (потребуется пакет конфигурации).

### 4.3. Realtime (SignalR / WebSockets)

`Chats` и `Chat.Messages` — наблюдаемые коллекции, поэтому входящие сообщения можно добавлять напрямую. Но **обновлять UI-коллекции нужно в UI-потоке**.

Пример с SignalR:

```csharp
public sealed class RealtimeChatService : IChatService, IAsyncDisposable
{
    private readonly HubConnection _hub;
    private readonly RealChatService _rest;

    public ObservableCollection<Chat> Chats => _rest.Chats;

    public RealtimeChatService(RealChatService rest, HubConnection hub)
    {
        _rest = rest;
        _hub = hub;

        _hub.On<MessageDto>("messageReceived", dto =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var chat = _rest.GetChat(dto.ChatId);
                if (chat is null)
                {
                    return;
                }

                chat.Messages.Add(new Message
                {
                    Id = dto.Id,
                    Body = dto.Body,
                    Timestamp = dto.Timestamp,
                    IsOutgoing = dto.IsOutgoing,
                    IsRead = dto.IsRead
                });

                chat.PreviewText = dto.Body;
                chat.LastMessageTime = dto.Timestamp;

                if (!dto.IsOutgoing)
                {
                    chat.UnreadCount++;
                }
            });
        });
    }

    public Task StartAsync() => _hub.StartAsync();

    // Остальные методы делегируют в _rest.

    public ValueTask DisposeAsync() => _hub.DisposeAsync();
}
```

Рекомендации:

- Сервер должен присылать стабильный `Message.Id`, иначе возможны дубли после `SendMessageAsync` + echo.
- Если сервер возвращает собственное сообщение обратно в realtime-канал, сравнивайте `Id` и не добавляйте повторно.
- Непрочитанные лучше считать на сервере и присылать `UnreadCount`, а не инкрементировать на клиенте — иначе рассинхронизация при нескольких устройствах.
- При переключении чата `MarkAsRead` вызывается автоматически; серверный счётчик должен сбрасываться тем же запросом.

### 4.4. Потоки и `ObservableCollection`

- `GetChatsAsync`, `SendMessageAsync` вызываются из UI-потока (из команд), поэтому `await` возвращается в UI-контекст — добавлять элементы можно без `Dispatcher`.
- Если данные приходят из фонового потока (SignalR, таймер, `Task.Run`), оборачивайте изменения в `Dispatcher.UIThread.Post(...)` или `InvokeAsync(...)`.
- Не заменяйте `chat.Messages` новым экземпляром после того, как UI уже привязан: `ItemsControl` держит ссылку на исходную коллекцию. Очищайте и заполняйте существующую (`Clear()` + `Add`).
- `Chat` и `Message` — `ObservableObject`; меняйте свойства через сеттеры, а не пересоздавайте объекты, если хотите точечных обновлений.

### 4.5. Ограничения текущего контракта

| Ограничение | Следствие | Рекомендация |
|---|---|---|
| `MarkAsRead` синхронный `void` | Нельзя дождаться ответа сервера | Оптимистично сбрасывать счётчик, запрос — fire-and-forget с логированием; при необходимости расширить интерфейс до `Task MarkAsReadAsync` |
| Нет методов для удаления/редактирования/вложений | UI их пока не поддерживает | Добавлять в интерфейс вместе с UI-сценариями |
| Нет пагинации сообщений | `GetChatsAsync` должен вернуть историю целиком | Для больших историй добавить `GetMessagesAsync(chatId, before, limit)` и подгрузку при скролле |
| Нет статуса доставки | `IsRead` — единственный флаг | Расширить `Message` полями `DeliveryState` при необходимости |
| `GetChat` синхронный | Работает только по локальному кэшу | Кэшировать диалоги после `GetChatsAsync` |

### 4.6. Чек-лист бэкенд-разработчика

- [ ] `RealChatService` реализует все 5 членов `IChatService`.
- [ ] `GetChatsAsync` заполняет `Chats` и возвращает тот же набор экземпляров.
- [ ] `SendMessageAsync` **добавляет** сообщение в `chat.Messages` и обновляет превью/время/unread.
- [ ] `MarkAsRead` сбрасывает `UnreadCount`.
- [ ] `GetChat` находит чат по `Id`.
- [ ] Все изменения наблюдаемых коллекций происходят в UI-потоке.
- [ ] `App.axaml.cs` (21–22) переключён на `RealChatService`.
- [ ] Ошибки сети не роняют приложение (обработаны в сервисе или команде).
- [ ] Проверены сценарии: первый запуск, отправка, переключение чата, поиск, повторный запуск.
- [ ] `dotnet build` проходит без новых ошибок.

---

## 5. 🚀 Сборка и запуск

### 5.1. Требования

- .NET SDK **10** (проект таргетит `net10.0`).
- macOS, Windows или Linux с поддержкой Avalonia Desktop.
- Интернет при первой сборке — для восстановления NuGet-пакетов.

Проверка SDK:

```bash
dotnet --version
```

### 5.2. Сборка

```bash
cd "AeroChat V2/AeroChat"
dotnet restore
dotnet build
```

Ожидаемый результат: `Build succeeded`.

Возможное предупреждение:

```text
warning NU1903: Package 'Tmds.DBus.Protocol' 0.20.0 has a known high severity vulnerability
```

Это транзитивная зависимость Avalonia (Linux/DBus). На работу приложения не влияет; для «чистой» сборки можно подавить `NU1903` в `.csproj` или обновить Avalonia, когда выйдет версия с исправленной зависимостью.

### 5.3. Запуск

```bash
cd "AeroChat V2/AeroChat"
dotnet run
```

Или собрать и запустить без повторной сборки:

```bash
dotnet run --no-build
```

### 5.4. Публикация

```bash
# macOS (Apple Silicon)
dotnet publish -c Release -r osx-arm64 --self-contained

# Windows
dotnet publish -c Release -r win-x64 --self-contained

# Linux
dotnet publish -c Release -r linux-x64 --self-contained
```

Готовые файлы — в `bin/Release/net10.0/<rid>/publish/`.

### 5.5. Типовые проблемы

| Симптом | Причина | Решение |
|---|---|---|
| `NETSDK1045` / «SDK does not support net10.0» | Установлен более старый SDK | Установить .NET 10 SDK или изменить `TargetFramework` на доступную версию (например, `net9.0`) |
| `Avalonia.Native was not able to start the RenderTimer` | Запуск в среде без графической сессии (CI, sandbox) | Запускать на обычном рабочем столе; для проверки рендера использовать headless-платформу Avalonia |
| Не отображается фон Bliss | Файл не попал в `Assets/` или переименован | Проверить путь `avares://AeroChat/Assets/bliss.jpg` и `<AvaloniaResource Include="Assets\**" />` |
| Шрифт выглядит системным | Неверный URI шрифта | Должно быть `avares://AeroChat/Assets/Fonts#Open Sans`, файлы — в `Assets/Fonts/` |
| Окно без рамки нельзя двигать | Сломан обработчик titlebar | Проверить `OnTitleBarPointerPressed` в `MainWindow.axaml.cs` (124–144) |
| Enter не отправляет | `SendMessageCommand.CanExecute` = false | Проверить, что чат выбран и текст не пустой (`CanSendMessage`, 154–155) |

---

## 6. 🧭 Быстрая карта изменений

| Задача | Файл(ы) |
|---|---|
| Добавить/изменить пользователя | `Services/MockChatService.cs`, 73–82 |
| Добавить диалог или сообщения | `Services/MockChatService.cs`, 84–140 |
| Изменить стартовый чат | `ViewModels/MainViewModel.cs`, 98 |
| Поменять тексты интерфейса | `Views/MainWindow.axaml` |
| Изменить цвета, градиенты, отступы, шрифты | `Styles/AeroTheme.axaml` |
| Изменить структуру списка чатов | `Views/MainWindow.axaml`, `ChatItemTemplate` (23–98) |
| Изменить пузырь сообщения | `Views/MainWindow.axaml`, `MessageTemplate` (101–136) |
| Изменить логику отправки/поиска/навигации | `ViewModels/MainViewModel.cs` |
| Изменить поведение окна (drag, resize, Enter) | `Views/MainWindow.axaml.cs` |
| Заменить мок на реальный API | `Services/RealChatService.cs` (создать) + `App.axaml.cs`, 21–22 |
| Заменить фон | `Assets/bliss.jpg` (+ копия `chat-baclground.jpg`) |

---

## 7. Итог

- **Один экран, одна ViewModel** — вся логика сосредоточена в `MainViewModel`, весь визуал — в `MainWindow.axaml` + `AeroTheme.axaml`.
- **Единственная точка интеграции с бэкендом** — `IChatService`; замена реализации происходит в `App.axaml.cs` и не затрагивает XAML.
- **Наблюдаемые модели и коллекции** обеспечивают живое обновление списка чатов, ленты сообщений, бейджей и шапки без ручного управления UI.
- **Моковые данные изолированы** в `MockChatService.Seed()` — их можно менять, не трогая логику и вёрстку.
- **Кастомный chrome** реализован в code-behind и не мешает MVVM-слою: окно знает только о `MainViewModel` и событии прокрутки.
