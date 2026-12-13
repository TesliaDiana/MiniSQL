# MiniSQL

![CI](https://github.com/TesliaDiana/MiniSQL/actions/workflows/ci.yml/badge.svg)
Вбудований реляційний рушій баз даних на C# (.NET 8), написаний з нуля: без ORM, сторонніх СУБД і готових парсерів. Дані зберігаються в одному бінарному файлі `.db` сторінками по 4096 байт. Проєкт також слугує полігоном для просунутого тестування: property-based, fuzzing, диференційного та мутаційного тестування й бенчмаркінгу.

Повний дизайн-документ: [docs/DESIGN.md](docs/DESIGN.md).

## Можливості

- **SQL:** `CREATE TABLE`, `DROP TABLE`, `INSERT`, `SELECT` (`WHERE`, `ORDER BY`, `LIMIT`/`OFFSET`, `INNER JOIN`), `UPDATE`, `DELETE`.
- **Типи:** `INT`, `DOUBLE`, `BOOL`, `TEXT`/`VARCHAR` (UTF-8) та `NULL` через Null Bitmap.
- **Тризначна логіка SQL** (`TRUE` / `FALSE` / `NULL`) та статична типізація виразів.
- **Зберігання:** Slotted Page, Heap File, Buffer Pool з алгоритмом LRU, каталог на Page 0.
- **Виконання:** Volcano-ітератори (`SeqScan`, `Filter`, `Sort`, `Limit`, `Projection`, `NestedLoopJoin`).
- **Парсинг:** рукописні Lexer і Pratt Parser, семантичний Binder.
- **Інтерфейси:** інтерактивний REPL та бібліотечне API `DatabaseEngine`.

## Швидкий старт

Потрібен [.NET 8 SDK](https://dotnet.microsoft.com/download) або новіший.

```
dotnet build
dotnet run --project MiniSQL.CLI -- demo.db
```

Приклад сесії:

```
minisql> CREATE TABLE users (id INT NOT NULL, name TEXT);
Table 'users' created.
minisql> INSERT INTO users VALUES (1, 'Олена'), (2, 'Bob');
2 row(s) inserted.
minisql> SELECT * FROM users ORDER BY name;
+----+-------+
| id | name  |
+----+-------+
|  2 | Bob   |
|  1 | Олена |
+----+-------+
(2 rows)
minisql> .schema
CREATE TABLE users (id INT NOT NULL, name TEXT);
minisql> .exit
```

Команди REPL: `.tables`, `.schema [таблиця]`, `.help`, `.exit` (також `exit` / `quit`). Інструкції закінчуються на `;` і можуть займати кілька рядків. Дані записуються на диск після кожної інструкції, що їх змінила.

### Використання як бібліотеки

```csharp
using MiniSQL.Core.Engine;

using var db = DatabaseEngine.Open("app.db");

db.Query("CREATE TABLE users (id INT NOT NULL, name TEXT)");
db.Query("INSERT INTO users VALUES (1, 'Олена'), (2, 'Bob')");

QueryResult result = db.Query("SELECT id, name FROM users ORDER BY name");
foreach (var row in result.Rows)
{
    Console.WriteLine($"{row[0].AsInt32}: {row[1].AsString}");
}
```

Тип рядка результату називається `MiniSQL.Core.Common.Tuple` і збігається за ім'ям із `System.Tuple`. Якщо ви називаєте його явно, а не через `var`, додайте аліас: `using Tuple = MiniSQL.Core.Common.Tuple;`.

`ExecuteScript` виконує кілька інструкцій через `;` (спочатку розбирає весь скрипт, тож синтаксична помилка не залишає наполовину виконаного скрипта). Рушій однопотоковий.

## Підтримуваний SQL

```sql
CREATE TABLE t (id INT NOT NULL, name VARCHAR(64), score DOUBLE, active BOOL);
DROP TABLE t;

INSERT INTO t [(col, ...)] VALUES (expr, ...) [, (expr, ...)];

SELECT * | table.* | expr [[AS] alias], ...
FROM t
[[INNER] JOIN t2 ON condition] ...
[WHERE condition]
[ORDER BY expr [ASC | DESC], ...]
[LIMIT n] [OFFSET m];

UPDATE t SET col = expr [, ...] [WHERE condition];
DELETE FROM t [WHERE condition];
```

- **Вирази:** літерали (`42`, `3.14`, `'рядок'` з екрануванням `''`, `TRUE`, `FALSE`, `NULL`), колонки (`col`, `table.col`), `+ - * /`, унарні `+ -`, порівняння `= != <> < <= > >=`, `AND`, `OR`, `NOT`, `IS [NOT] NULL`, дужки.
- **Коментарі:** `-- рядковий` та `/* блоковий */`.
- **Типи:** цілі 32-бітні з перевіркою переповнення; `INT` автоматично розширюється до `DOUBLE`; порівняння числа з рядком це помилка на етапі прив'язки.
- **Сортування:** `NULL` вважається найменшим значенням (перший при `ASC`, останній при `DESC`).

### Обмеження

- Таблиця в `FROM` одна, до неї додаються `INNER JOIN`. Аліасів таблиць немає (self-join неможливий), зовнішніх з'єднань немає.
- `FROM` обов'язковий: `SELECT 1` без таблиці є синтаксичною помилкою.
- Глибина виразу (вкладені дужки та довгі ланцюги операторів) обмежена 128; глибші вирази дають синтаксичну помилку.
- Немає агрегатних функцій, `GROUP BY`, підзапитів, індексів (B+Tree), Hash Join, журналу (WAL), транзакцій і конкурентного доступу. Аварійне завершення процесу без `Flush`/`Dispose` може залишити файл пошкодженим; REPL скидає зміни на диск після кожної інструкції, що їх змінила.
- Довжина в `VARCHAR(n)` розбирається, але не перевіряється.
- Рядок (у серіалізованому вигляді) не більший за 4076 байтів, один рядковий стовпець не більший за 65 535 байтів UTF-8.
- Каталог таблиць займає одну сторінку (Page 0, 4096 байтів): це обмежує кількість таблиць і колонок.
- `DROP TABLE` не повертає сторінки до вільного списку, файл `.db` лише зростає.
- ORDER BY приймає номер колонки результату (ORDER BY 2).
- Числа з експонентою (1e2) не підтримуються: число не може одразу переходити в букви.
- Числа без цілої або дробової частини (`.5`, `5.`) не підтримуються: пиши `0.5` і `5.0`.
- Немає `LIKE`, `IN`, `BETWEEN`, `CASE`, оператора конкатенації `||`, функцій і `DISTINCT`.
- Порядок текстових значень: за кодовими точками Unicode (як у SQLite).
- Між сторінками вільне місце не відстежується (free list немає): INSERT іде від останньої відомої хвостової сторінки й переходить лише вперед. Звільнене місце (слоти й байти після ущільнення) використовується повторно лише на тій сторінці, куди потрапила вставка. Після повторного відкриття файлу перша вставка проходить ланцюжок з початку й може заповнити діри на ранніх сторінках.
- Усі ключові слова зарезервовані, зокрема й синоніми типів (`INT`/`INTEGER`, `DOUBLE`/`FLOAT`, `BOOL`/`BOOLEAN`, `TEXT`/`STRING`, `VARCHAR`), а також `ON`, `BY`, `SET`, `VALUES`, `AS`, `IS`, `ASC`, `DESC`, `TRUE`, `FALSE` тощо. Лапкових ідентифікаторів немає, тож колонку з такою назвою створити неможливо.
- Імена таблиць і колонок нечутливі до регістру.
- Текст з одиночним (непарним) сурогатом відхиляється з помилкою виконання, бо не є коректним UTF-8.
- `TableFormatter` вирівнює колонки за кількістю символів UTF-16, тому CJK та емодзі (подвійна ширина) можуть зсувати таблицю.
- Аліас із `SELECT` у `ORDER BY` працює лише як ціле ім'я: `ORDER BY next_age` дозволено, а `ORDER BY next_age + 1` дає помилку «Column 'next_age' does not exist». У виразах можна використовувати лише колонки таблиць.
- Помилки файлової системи (`IOException`: файл зайнятий іншим процесом, немає місця на диску тощо) не загортаються в `MiniSqlException`. Користувач бібліотеки має ловити їх окремо; CLI ловить їх при відкритті файлу.
- `SELECT DISTINCT` дає синтаксичну помилку «DISTINCT is not supported» (слово `distinct` лишається доступним як ім'я колонки).

### Відмінності від SQLite

Диференційні тести порівнюють MiniSQL із SQLite. Генератор свідомо обходить такі відомі відмінності:

| Тема | MiniSQL | SQLite |
|---|---|---|
| Ділення на нуль | помилка виконання | `NULL` |
| Цілі числа | 32-бітні, помилка при переповненні | 64-бітні |
| `-0.0` | зберігається | повертається як `0.0` |
| Типізація | статична: помилка типів до виконання (`INSERT` INT у BOOL, `'1'` у DOUBLE, INT у TEXT відхиляються) ; WHERE flag = 1 та NOT 1 теж відхиляються на етапі прив'язки | динамічна, значення перетворюються |
| `JOIN ... ON` із пізнішою таблицею | помилка (SQL-92, 7.5): умова бачить лише таблиці ліворуч | приймає |
| `OFFSET` без `LIMIT` | дозволено | синтаксична помилка |
| Від'ємний `LIMIT` | синтаксична помилка (`LIMIT -1`) | означає «без ліміту» |
| Порядок рядків без `ORDER BY` | порядок вставки (не гарантується) | не гарантується |

## Архітектура

```
CLI REPL / DatabaseEngine
        │ SQL
        ▼
Lexer ► Pratt Parser ► AST
        ▼
Binder (семантика, типи, розгортання *) ► Bound AST
        ▼
Планувальник ► Volcano-оператори (SeqScan, NestedLoopJoin, Filter, Sort, Limit, Projection)
        ▼
TableHeap ► SlottedPage ► TupleSerializer
        ▼
BufferPoolManager (LRU) ► DiskStorageManager (Stream, зазвичай FileStream, блоки по 4096 байтів)
```

```
MiniSQL.Core/        рушій: Common, Storage, Parsing, Binding, Execution, Engine, Exceptions
MiniSQL.CLI/         REPL і форматер таблиць
MiniSQL.Tests/       xUnit-тести: unit, property, fuzzing, differential, mutation-oriented
MiniSQL.Benchmarks/  BenchmarkDotNet
docs/                дизайн-документ
scripts/             допоміжні скрипти (аналіз мутантів)
```

## Тестування

```
dotnet test                                  # усі тести
dotnet test --filter "Category!=Slow"        # без повільних (фазз рушія, диференційний тест)
MINISQL_DIFF_SEEDS=2000 dotnet test --filter "FullyQualifiedName~Differential"   # довший диференційний прогін (Git Bash, Linux, macOS) у PowerShell спершу $env:MINISQL_DIFF_SEEDS=2000
```

Кількість тестів дивіться у виводі dotnet test: число в README швидко застаріває.

| Рівень | Інструмент | Де |
|---|---|---|
| Unit | xUnit + FluentAssertions | `Parsing`, `Binding`, `Common`, `Execution`, `Storage`, `Engine`, `Cli` |
| Property-based | FsCheck.Xunit | `Properties/`: round-trip серіалізації, еквівалентність регістру й пробілів у парсері, потужність JOIN, модельний тест `SlottedPage` |
| Fuzzing | детерміновані seed-и | `Fuzzing/`: сторінки, кортежі, каталог, лексер/парсер, файли БД, випадкове навантаження на рушій |
| Ін'єкція збоїв | `SpyDisk.FailWritesAfter` | `Fuzzing/WriteFailureTests`: збій запису сторінки на кожній позиції запису, яку робить сценарій INSERT/UPDATE/DELETE; рушій кидає лише `MiniSqlException` (або `IOException`, якщо збій дає файлова система) і лишається робочим |
| Диференційне | `Microsoft.Data.Sqlite` | `Differential/`: випадкові сценарії порівнюються з SQLite, при розбіжності скрипт автоматично мінімізується |
| Мутаційне | Stryker.NET 4.8.1 | `stryker-config.json`, тести-вбивці мутантів лежать поруч із тестами своїх класів |

### Метрики якості

| Метрика | Ціль | Результат |
|---|---|---|
| Покриття рядків (`MiniSQL.Core`) | > 90 % | **99,2 %** (3391 із 3416) |
| Покриття гілок | > 90 % | **97,4 %** (1327 із 1362) |
| Mutation Score | ≥ 85 % | **97,49 %** (1529 вбито, 27 таймаутів, 37 вижив, 3 без покриття, із 1596 оцінених мутантів) |
| Саботажі | PowerShell-скрипт | `scripts/run-sabotages.ps1`: понад 70 ручних ін'єкцій малих помилок (бінарний формат, буферний пул, парсер, біндер, виконавець), кожна має бути виявлена хоч одним тестом: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/run-sabotages.ps1` |
| Cache Hit Ratio LRU на гарячих даних | > 85 % | **89,2 % – 99,0 %** (перевіряється тестом `BufferPoolHitRatioTests`) |

Mutation Score вище виміряно конфігурацією `stryker-config.json` (без рядкових мутантів і без повільних тестів). Конфігурація `stryker-config.full.json` (рівень Complete, рядкові мутанти й повільні тести включено) дає **97,14 %** (1679 вбито, 188 таймаутів, 29 вижило, 26 без покриття, із 1922 оцінених). Обидва запуски: Stryker.NET 4.8.1.

Живі мутанти не змінюють спостережуваної поведінки або недосяжні. Основні групи:

- прапорці `isDirty` у `CatalogManager` та `TableHeap` (`NewPage` уже позначає сторінку брудною);
- запис нулів у вже обнулений буфер, `checked` на значеннях, що не можуть переповнитися, та параметр `encoderShouldEmitUTF8Identifier`;
- дублюючі перевірки (`ArgumentNullException.ThrowIfNull`, `ThrowIfDisposed`, повторний `Close`/`Dispose`): нижній шар кидає той самий виняток;
- `SeqScanOperator`: `TableHeap.Scan` не тримає ресурсів між `yield`, тому `Dispose` перебору не спостерігається;
- `<=` замість `<` у циклах по слотах і порівняннях біндінг-пріоритетів, зсуви `>>>` проти `>>` на невід'ємних числах, `|=` проти `^=` на нульових бітах;
- недосяжні захисні гілки (`Parser.Peek`, `ExpressionEvaluator.ToDouble`, приватний `GetEnumerator` у `JoinedRow`, перевірка розміру буфера в `WriteCatalogToBuffer`);
- невикористані приватні поля `DataValue` (`_boolValue` для не-булевих значень).
Не покрито 25 рядки із 3416 (деталі в `coverage-report/index.html`). Stryker у безпечному режимі пропустив мутанти в шести методах (`TableHeap.InsertSerializedTuple`, `CatalogManager.CreateTable`, `DropTable`, `LoadCatalogFromBuffer`, `ExpressionEvaluator.EvaluateComparison`, `RowValidator.Build`): після його перетворень вони не компілюються. Ці методи покриті тестами, але в Mutation Score не враховані.
- `SlottedPage.ValidateIntegrity` / `TryMarkRange`: `overlappingSlot` не буває нулем (перший слот не може перетнутись із попередніми), `>>` проти `>>>` на невід'ємних числах, `|=` проти `^=` після перевірки, що біти вільні;
- `Binder.BindScope`: для однієї таблиці префіксована схема дає ті самі індекси, тож умова `_isJoin` при виборі схеми пошуку еквівалентна;
- звільнення перечитувача в `SeqScanOperator`: `TableHeap.Scan` знімає піни до кожного `yield`, тож це не спостерігається.

Покриття та мутаційний аналіз:

```
dotnet tool restore
dotnet test MiniSQL.Tests --collect:"XPlat Code Coverage" --settings coverlet.runsettings --results-directory TestResults
dotnet reportgenerator -reports:"TestResults/*/coverage.cobertura.xml" -targetdir:coverage-report -reporttypes:"Html;TextSummary"

cd MiniSQL.Tests
dotnet stryker                                       # основна конфігурація
dotnet stryker --config-file stryker-config.full.json   # повна: рядкові мутанти й повільні тести
```

Stryker.NET 4.8.1 з маніфесту інструментів перевірено з .NET 9 SDK. З .NET 10 SDK ця версія зупиняється з `System.FormatException`, а 5.1.0 на .NET 9 SDK не встановлюється (`DotnetToolSettings.xml was not found`). Для .NET 10 SDK запускайте 5.1.0 поза маніфестом.

Перед повторним запуском покриття видаляйте `TestResults` і `coverage-report`, інакше звіти зіллються. `scripts/list-survivors.ps1` виводить мутантів, що вижили: `powershell -ExecutionPolicy Bypass -File scripts/list-survivors.ps1`. `scripts/run-sabotages.ps1` вносить у код навмисні помилки (саботажі) і перевіряє, що тести їх помічають; запускати з чистого git-дерева.

## Бенчмарки

```
dotnet run -c Release --project MiniSQL.Benchmarks -- --hit-ratio
dotnet run -c Release --project MiniSQL.Benchmarks -- --filter "*InsertBenchmarks*"
dotnet run -c Release --project MiniSQL.Benchmarks -- --filter "*BufferPoolBenchmarks*"
dotnet run -c Release --project MiniSQL.Benchmarks -- --filter "*DeserializationBenchmarks*"
dotnet run -c Release --project MiniSQL.Benchmarks -- --filter "*JoinBenchmarks*"
```

Середовище: Windows 11, .NET 8.0.20 (SDK 9.0.305), X64 RyuJIT AVX2, BenchmarkDotNet 0.14.0 (модель процесора BenchmarkDotNet не визначив).

### Вставка (10 000 рядків; час і алокації на одну вставку)

Повний шлях через SQL (Lexer, Parser, Binder, виконавець) приблизно втричі повільніший за пряму вставку в `TableHeap`.Групування по 500 рядків в одну інструкцію скорочує час вставки лише на 18 % (2 025 → 1 651 нс, пропускна здатність зростає на 23 %): основна вартість припадає не на розбір самої інструкції, а на побудову AST, біндинг і обчислення виразів для кожного рядка.

| Сценарій | Час | Вставок за секунду | Алокації |
|---|---:|---:|---:|
| SlottedPage, числові рядки | 294,7 нс | 3,39 млн | 17 Б |
| SlottedPage, короткі рядки | 284,5 нс | 3,52 млн | 20 Б |
| SlottedPage, довгі рядки (200 Б) | 135,0 нс | 7,41 млн | 217 Б |
| Heap, числові рядки | 692,9 нс | 1,44 млн | 87 Б |
| Heap, короткі рядки | 597,0 нс | 1,67 млн | 93 Б |
| Heap, довгі рядки | 305,1 нс | 3,28 млн | 499 Б |
| SQL (`db.Query`), один рядок на інструкцію | 2 025 нс | 0,49 млн | 2 528 Б |
| SQL, пачки по 500 рядків | 1 651 нс | 0,61 млн | 1 316 Б |

Серіалізація не алокує: 17–20 Б на вставку це внесок буферів сторінок (4096 Б на ~240 рядків). Довгі рядки вставляються швидше за числові через лінійний пошук видаленого слота (`FindDeletedSlot`) при кожній вставці: на сторінці з числовими рядками ~240 слотів, із довгими ~19.

### Буферний пул (10 000 звернень до 100 сторінок з файлу)

| Доступ | Пул | Hit ratio | Час на звернення |
|---|---:|---:|---:|
| Гарячий (90 % на 3 сторінки) | 5 | 89,2 % | 416,9 нс |
| Гарячий | 20 | 91,6 % | 344,3 нс |
| Гарячий | 100 | 99,0 % | 81,3 нс |
| Рівномірний | 5 | 5,0 % | 3 244,0 нс |
| Рівномірний | 20 | 20,1 % | 2 852,2 нс |
| Рівномірний | 100 | 99,0 % | 81,0 нс |

Промах (читання сторінки з файлу) коштує ≈ 3,3 мкс, влучання ≈ 50 нс. LRU тримає hit ratio вище 85 % на гарячих даних навіть при пулі на 5 сторінок, а при рівномірному доступі ефект кешу прямо залежить від частки сторінок у пулі. У рядках для пулу 100 враховано 100 холодних промахів.

### Вичитування 50 000 рядків

| Спосіб | Час | Відношення | Алокації |
|---|---:|---:|---:|
| `SlottedPage`, буфери в пам'яті | 6,21 мс | 1,00 | 14,42 МБ |
| `TableHeap`, скан файлу через буферний пул | 7,90 мс | 1,27 | 16,79 МБ |
| JSON (`System.Text.Json`), з файлу | 31,06 мс | 5,01 | 10,46 МБ |
| JSON, з пам'яті | 30,09 мс | 4,85 | 10,46 МБ |

Бінарний формат приблизно в 5 разів швидший за JSON. Скан з файлу лише на 27 % повільніший за буфери в пам'яті. Алокацій у нас більше, ніж у JSON: кожен `Tuple` тримає копію масиву значень і власну бітову маску, зате JSON створює більше об'єктів Gen1/Gen2.

### Nested Loop Join (збіг 1:1)

| N | SeqScan | INNER JOIN | Час на пару рядків | Алокації JOIN |
|---:|---:|---:|---:|---:|
| 100 | 142 мкс | 7,22 мс | 722 нс | 2,5 МБ |
| 1 000 | 712 мкс | 148,1 мс | 148 нс | 249 МБ |
| 5 000 | 2,97 мс | 3,75 с | 150 нс | 6,1 ГБ |

Складність `O(N·M)` підтверджена: від N = 1 000 до 5 000 (у 5 разів) час JOIN зростає у 25,3 раза (теорія: 25). При N = 100 цифри спотворюють прогрів JIT і фіксовані витрати. SeqScan зростає приблизно лінійно. Витрати на пару (~150 нс і ~245 Б) дає перечитування внутрішньої таблиці для кожного зовнішнього рядка: кожен прохід `SeqScan` заново десеріалізує рядки. Умова обчислюється над «вікном» на два рядки без створення `Tuple`, а об'єднаний кортеж будується лише при збігу.

## Відомі напрямки оптимізації

За результатами бенчмарків:

1. `SlottedPage.TryInsertTuple`: пошук видаленого слота лінійний за кількістю слотів при кожній вставці.
2. `NestedLoopJoinOperator`: для рівності можна матеріалізувати внутрішню таблицю або додати Hash Join.
3. `Tuple`: подвійне копіювання масиву значень при десеріалізації.
4. `INSERT`/`UPDATE`: розмір рядка та UTF-8 довжина текстових значень рахуються кілька разів (у `RowValidator.Build`, `TableHeap.InsertTuple`, на початку `Serialize` і ще раз при записі кожного рядка). Достатньо порахувати один раз і передати далі.
5. Не реалізовано (stretch goal дизайн-документа): B+Tree-індекс.
