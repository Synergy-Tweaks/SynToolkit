<div align="center">

<img src="../docs/images/banner.svg" width="100%" alt="SynToolkit">

**Панель управления SynergyOS: tweaks, приложения, планы электропитания и исправления в одном месте**

[![Latest release](https://img.shields.io/github/v/release/Synergy-Tweaks/SynToolkit?label=release&color=2f80ed)](https://github.com/Synergy-Tweaks/SynToolkit/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/Synergy-Tweaks/SynToolkit/total?label=downloads&color=2ea44f)](https://github.com/Synergy-Tweaks/SynToolkit/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011-0078D4)](#-требования)
[![License](https://img.shields.io/badge/license-GPL--3.0-A42E2B?logo=gnu&logoColor=white)](../LICENSE)
[![Discord](https://img.shields.io/discord/1395215998646489211?color=5865F2&logo=discord&logoColor=white&label=Discord)](https://dsc.gg/kwanteks)

[Возможности](#-возможности) · [Отмена изменений](#-отмена-изменений) · [Загрузка](#-загрузка) · [Сборка из исходного кода](#-сборка-из-исходного-кода) · [Сообщество](#-сообщество)

[English](../README.md) · [ไทย](README.th.md) · [العربية](README.ar.md) · [Deutsch](README.de.md) · [Español](README.es.md) · [Français](README.fr.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Português (Portugal)](README.pt-PT.md) · **Русский** · [Svenska](README.sv.md) · [Türkçe](README.tr.md) · [Tiếng Việt](README.vi.md) · [简体中文](README.zh-CN.md)

</div>

<picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/screenshots/home-ru-dark.webp"><img src="../docs/images/screenshots/home-ru-light.webp" width="100%" alt="SynToolkit: Главная"></picture>

<br>

SynToolkit — приложение на WinUI 3, которое создаёт [Kwanteks](https://github.com/kwanteks) в рамках [Synergy-Tweaks](https://github.com/Synergy-Tweaks). Сначала установите [SynergyOS](https://github.com/Synergy-Tweaks/SynergyOS), а затем настройте систему под свой компьютер с помощью SynToolkit.

## ✨ Возможности

<table>
<tr>
<td width="50%" valign="top"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/features/tweaks-ru-dark.svg"><img src="../docs/images/features/tweaks-ru-light.svg" width="100%" alt="SynToolkit: Tweaks"></picture><br><b>Tweaks</b><br>Настраивайте производительность, сеть, конфиденциальность и интерфейс. У каждого пункта есть пояснение.</td>
<td width="50%" valign="top"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/features/history-ru-dark.svg"><img src="../docs/images/features/history-ru-light.svg" width="100%" alt="SynToolkit: История tweaks"></picture><br><b>История tweaks</b><br>Смотрите, что и когда вы изменили, отменяйте отдельные изменения или возвращайте исходное значение.</td>
</tr>
<tr>
<td width="50%" valign="top"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/features/installer-ru-dark.svg"><img src="../docs/images/features/installer-ru-light.svg" width="100%" alt="SynToolkit: Установщик"></picture><br><b>Установщик</b><br>Устанавливайте приложения по одному или очередью. Пакеты берутся из каталога WinGet.</td>
<td width="50%" valign="top"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/features/power-plans-ru-dark.svg"><img src="../docs/images/features/power-plans-ru-light.svg" width="100%" alt="SynToolkit: Планы электропитания"></picture><br><b>Планы электропитания</b><br>Импортируйте, изменяйте, сравнивайте и включайте планы электропитания Windows. К прежнему плану можно вернуться.</td>
</tr>
<tr>
<td width="50%" valign="top"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/features/gpu-ru-dark.svg"><img src="../docs/images/features/gpu-ru-light.svg" width="100%" alt="SynToolkit: GPU"></picture><br><b>GPU</b><br>Скачивайте драйверы NVIDIA и AMD, убирайте лишнее из пакета перед установкой или удаляйте остатки.</td>
<td width="50%" valign="top"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/features/display-ru-dark.svg"><img src="../docs/images/features/display-ru-light.svg" width="100%" alt="SynToolkit: Экран"></picture><br><b>Экран</b><br>Располагайте мониторы и задавайте масштаб, разрешение, частоту обновления, ориентацию и HDR.</td>
</tr>
<tr>
<td width="50%" valign="top"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/features/attention-ru-dark.svg"><img src="../docs/images/features/attention-ru-light.svg" width="100%" alt="SynToolkit: Требует внимания"></picture><br><b>Требует внимания</b><br>Проверяет драйверы, место на диске, точки восстановления, часы Windows и обновления приложений. У многих пунктов есть кнопка для исправления.</td>
<td width="50%" valign="top"><picture><source media="(prefers-color-scheme: dark)" srcset="../docs/images/features/cleaner-ru-dark.svg"><img src="../docs/images/features/cleaner-ru-light.svg" width="100%" alt="SynToolkit: Очистка дисков"></picture><br><b>Очистка дисков</b><br>Находит временные файлы, кэш и остатки и показывает, что занимает место.</td>
</tr>
</table>

<table>
<tr>
<td width="50%" valign="top"><b>Удаление программ</b><br>Удаляет сразу несколько классических приложений и приложений из Store.</td>
<td width="50%" valign="top"><b>Игры</b><br>Показывает игры из Steam, Epic и GOG, а также добавленные вами.</td>
</tr>
<tr>
<td width="50%" valign="top"><b>Микшер громкости</b><br>Настраивает и запоминает громкость каждого приложения и переключает устройство вывода.</td>
<td width="50%" valign="top"><b>Характеристики</b><br>Показывает оборудование и версию Windows, а также загрузку процессора в реальном времени.</td>
</tr>
<tr>
<td width="50%" valign="top"><b>Безопасность</b><br>Управляет Defender, изоляцией ядра, средствами защиты от уязвимостей и UAC.</td>
<td width="50%" valign="top"><b>Внешний вид и языки</b><br>Светлая и тёмная темы, необязательная зимняя тема и 15 языков. Некоторые переведены лишь частично.</td>
</tr>
</table>

<sub>На снимках показана текущая ветка <code>main</code>. Непереведённый текст отображается на английском. Некоторых частей, например меню с группами и истории tweaks, ещё нет в версии 1.8. В анимациях показаны примерные данные.</sub>

## ⏪ Отмена изменений

Прежде чем tweak изменит значение реестра или службу Windows, SynToolkit сохраняет текущее состояние на вашем компьютере. Затем на странице **Главная** или **Восстановление** можно:

- Нажать **Отменить**, чтобы вернуть состояние непосредственно перед изменением.
- Нажать **Вернуть исходное**, чтобы вернуть состояние до первого изменения через SynToolkit. Если SynergyOS уже задала значение, вернётся именно оно.

Tweaks, которые меняют параметры загрузки или запускают внешние команды, пока нельзя отменить таким способом. Сначала создайте точку восстановления.

## 📦 Загрузка

Скачайте установщик на странице [GitHub Releases](https://github.com/Synergy-Tweaks/SynToolkit/releases/latest).

> [!IMPORTANT]
> Скачивайте SynToolkit только из этого репозитория или с официального сервера Discord. Мы не отвечаем за изменённые или перепакованные копии.

## 💻 Требования

- [SynergyOS](https://github.com/Synergy-Tweaks/SynergyOS) — поддерживаемая среда
- Windows 10 версии 2004 (сборка 19041) или новее либо Windows 11
- 64-разрядный компьютер и права администратора

## 🔧 Сборка из исходного кода

1. Установите [Visual Studio 2022](https://visualstudio.microsoft.com/vs/) с рабочей нагрузкой **.NET desktop development** и компонентами **Windows App SDK**.
2. Установите [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).
3. Откройте `SynToolkit.sln`, выберите запускаемый проект `SynToolkit` и платформу **x64**, затем запустите его.

Чтобы опубликовать сборку и создать установщик, установите [Inno Setup 6](https://jrsoftware.org/isinfo.php) и выполните:

```powershell
.\build-installer.ps1
```

Добавьте `-SkipInstaller`, чтобы только опубликовать, или `-SkipBuild`, чтобы использовать готовые файлы.

## 💬 Сообщество

[![Discord](https://img.shields.io/badge/Discord-Kwanteks-5865F2?logo=discord&logoColor=white)](https://dsc.gg/kwanteks) [![YouTube](https://img.shields.io/badge/YouTube-Kwanteks-FF0000?logo=youtube&logoColor=white)](https://www.youtube.com/@Kwanteks) [![GitHub Issues](https://img.shields.io/badge/GitHub-Issues-181717?logo=github&logoColor=white)](https://github.com/Synergy-Tweaks/SynToolkit/issues)

Задавайте вопросы в Discord, а об ошибках и идеях пишите в [Issues](https://github.com/Synergy-Tweaks/SynToolkit/issues). Текущие задачи показывает [доска проекта](https://github.com/orgs/Synergy-Tweaks/projects).

> [!TIP]
> Хотите помочь? Напишите комментарий к задаче, прежде чем начать: мы закрепим её за вами и избежим двойной работы.

<a href="https://github.com/Synergy-Tweaks/SynToolkit/graphs/contributors"><img src="https://contrib.rocks/image?repo=Synergy-Tweaks/SynToolkit&columns=18" alt="SynToolkit contributors"></a>

## 🙏 Благодарности

| Проект | Для чего используется |
| --- | --- |
| [WinUI 3 Gallery](https://apps.microsoft.com/detail/9P3JFPWWDZRC) | Галерея плиток на главной странице и связанные элементы интерфейса |
| [Windows Community Toolkit](https://github.com/CommunityToolkit/Windows) | Карточки настроек, анимации и инструменты MVVM |
| [Atlas Toolbox](https://github.com/Atlas-OS/atlas-toolbox) | Первоначальная структура |
| [Ameliorated Privacy+ Settings](https://github.com/Ameliorated-LLC/ame-settings-cli) | Идеи настроек персонализации |
| [Ameliorated App Fetch](https://github.com/Ameliorated-LLC/appfetch) | Подход к каталогу установщика |
| [Roomy](https://github.com/krezio/roomy) | Движок и основа UX для Drives Cleaner (MIT) |
| [SteamTrayWebHelper](https://github.com/NobbyBollocks/SteamTrayWebHelper) | Переключатель Steam WebHelper (GPL-3.0) |
| [Argus](https://github.com/Ray-lea/Argus) | Источник вдохновения для оформления README и анимированных примеров |

Портативные инструменты в `SynToolkit/Assets`, например CrystalDiskMark и 7-Zip, распространяются по собственным лицензиям. См. [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md) и [LICENSE-MIT.md](../LICENSE-MIT.md).

## ⭐ История звёзд

<a href="https://www.star-history.com/?repos=synergy-tweaks%2Fsyntoolkit&type=date&legend=top-left">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=synergy-tweaks/syntoolkit&type=date&theme=dark&legend=top-left">
    <img src="https://api.star-history.com/chart?repos=synergy-tweaks/syntoolkit&type=date&legend=top-left" alt="История звёзд">
  </picture>
</a>

## 📄 Лицензия

SynToolkit — свободное ПО по лицензии [GNU General Public License v3.0](../LICENSE).

<div align="center">
<br>
<sub>SynToolkit · Панель управления SynergyOS · Авторы: Kwanteks и участники проекта</sub>
</div>
