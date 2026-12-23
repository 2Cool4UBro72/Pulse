<div align="center">

<img src="docs/logo.png" alt="Logo de Pulse" width="96">

# Pulse

**Le gestionnaire des tâches Windows, en plus beau.**<br>
Sombre, en direct, et dans un seul `.exe`.

![Windows 10 et 11](https://img.shields.io/badge/Windows-10%20%7C%2011-4DD8FF?style=flat-square&labelColor=13161D)
![C# et WPF](https://img.shields.io/badge/C%23-WPF-FF7AC2?style=flat-square&labelColor=13161D)
![Aucune dépendance](https://img.shields.io/badge/d%C3%A9pendances-aucune-C8FF4D?style=flat-square&labelColor=13161D)

[Fonctionnalités](#fonctionnalités) · [Installation](#installation) · [Raccourcis](#raccourcis) · [Code](#code)

<br>

<img src="docs/pulse.png" alt="Fenêtre principale de Pulse" width="900">

</div>

## Fonctionnalités

<table>
<tr>
<td valign="top">

**📈 Tout en direct**<br>
Processeur, mémoire, carte graphique, disque et réseau, avec 60 secondes d'historique. La couleur de l'interface suit l'indicateur choisi.

**🎚️ Vumètre par cœur**<br>
La charge de chaque cœur logique, d'un coup d'œil.

**🔥 Les gourmands ressortent**<br>
Plus une case est colorée, plus le processus consomme. Vue par application ou par processus.

**🔎 Recherche et tri**<br>
Par nom ou PID, et sur toutes les colonnes.

**🛡️ Arrêt sans mauvaise surprise**<br>
Toujours une confirmation, et les processus vitaux de Windows sont protégés.

**🖱️ Clic droit**<br>
Priorité, emplacement du fichier, copie du chemin.

**🪟 Mode compact**<br>
Une petite fenêtre toujours visible, pratique en jeu.

</td>
<td width="250" valign="top">
<img src="docs/compact.png" alt="Mode compact de Pulse" width="230">
</td>
</tr>
</table>

## Installation

Clone le dépôt, puis lance dans son dossier :

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

`Pulse.exe` apparaît dans le même dossier. Rien à installer : le script utilise le compilateur C# fourni avec Windows.

> [!NOTE]
> Il faut Windows 10 ou 11 en 64 bits, avec .NET Framework 4.8 (déjà présent sur Windows 11). Pulse a été testé sur Windows 11.

## Raccourcis

| Touche | Action |
| :-- | :-- |
| <kbd>Ctrl</kbd> + <kbd>F</kbd> | Rechercher |
| <kbd>Échap</kbd> | Effacer la recherche |
| <kbd>Suppr</kbd> | Arrêter la tâche sélectionnée |
| <kbd>Ctrl</kbd> + <kbd>M</kbd> | Activer ou quitter le mode compact |
| <kbd>Ctrl</kbd> maintenu | Figer l'ordre de la liste |

> [!TIP]
> « Accès refusé » en arrêtant une tâche ? Le bouclier en haut de la fenêtre relance Pulse en administrateur.

## Code

| Fichier | Rôle |
| :-- | :-- |
| [`src/Main.xaml`](src/Main.xaml) | Interface et styles |
| [`src/App.cs`](src/App.cs) | Fenêtre, liste des processus et actions |
| [`src/Controls.cs`](src/Controls.cs) | Graphiques et vumètre |
| [`src/Sampler.cs`](src/Sampler.cs) | Mesures système |
| [`build.ps1`](build.ps1) | Compilation |

<details>
<summary><b>Détails techniques</b></summary>
<br>

- Les mesures viennent des API Windows et des compteurs de performance, une fois par seconde.
- La colonne E/S compte toutes les lectures et écritures d'un processus, pas seulement celles du disque.
- Le premier lancement peut prendre quelques secondes. Un cache de démarrage est ensuite gardé dans `%LOCALAPPDATA%\Pulse`.
- L'interface est en français uniquement.

</details>
