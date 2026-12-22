# ARTimes

[English](README.md)

Compagnon Windows d'[Assetto Rally Times](https://assettorallytimes.com) pour **Assetto Corsa Rally**.

> **En développement.** La première version envoie les résultats des rallyes multijoueur sur
> assettorallytimes.com.

## Bien débuter

Cinq images, de la clé de ton compte à ton premier rallye :

<details>
<summary>Afficher le guide</summary>

![1. Relie ARTimes à ton compte : génère la clé sur le site, ouvre les Réglages, colle-la](docs/guide/fr/artimes-bien-debuter-1-cle.png)
![2. Trouve ton rallye sur l'accueil](docs/guide/fr/artimes-bien-debuter-2-rallye.png)
![3. Entraîne-toi hors ligne avant l'épreuve](docs/guide/fr/artimes-bien-debuter-3-entrainement.png)
![4. Le jour J, capture en témoin avant de rejoindre le salon multijoueur](docs/guide/fr/artimes-bien-debuter-4-temoin.png)
![5. Organise tes propres rallyes](docs/guide/fr/artimes-bien-debuter-5-heberger.png)

</details>

## Ce qu'il fait

### Accueil : les rallyes d'assettorallytimes.com

Pour un rallye du site, tout se fait depuis l'accueil. Il lui faut la clé de ton compte : génère-la
sur le site (**Mon compte › Compagnon**) et colle-la dans les **Réglages**.

![Accueil, onglet À héberger : les rallyes du compte, dont une manche Ranked et un brouillon ; à droite, le rallye choisi, son départ, ses spéciales, sa distance, sa classe et le mot de passe du salon, puis son programme spéciale par spéciale, avec Lancer, M'entraîner et Copier dans ma bibliothèque](docs/screenshots/home.png)

<sub>Interface en anglais, données de démonstration : rallyes et championnat inventés ; les noms
des spéciales, des voitures et des calendriers sont ceux du jeu.</sub>

#### La liste

- **Deux onglets** : **À héberger**, les rallyes que tu organises, et **J'y participe**, ceux
  auxquels tu participes. Un rallye porte **Ranked** avec sa manche de championnat, **Brouillon** s'il
  n'est pas encore publié, **Envoyé** une fois ses résultats sur le site. La liste se met à jour
  toutes les 5 minutes, ou avec **Actualiser**.
- **Le rallye choisi** : départ à ton heure, spéciales et jours, distance, voiture ou classe, mot
  de passe du salon multijoueur (**Copier**), puis le programme spéciale par spéciale : jour,
  heure de départ, spéciale, longueur, météo et le parc d'assistance avant elle. **Voir sur le
  site** ouvre sa page.

#### Héberger un rallye, étape par étape

1. **Avant** de créer le salon multijoueur, jeu fermé : choisis le rallye et clique sur
   **Lancer**. ARTimes écrit le rallye dans le week-end de rallye en ligne de ta sauvegarde (après
   une copie de secours), avec sa voiture ou une voiture de sa classe si celle sélectionnée ne
   convient pas, redémarre en administrateur si besoin et démarre la capture du Live.
2. Lance le jeu et crée le salon multijoueur avec le mot de passe affiché : son week-end de rallye
   est déjà le rallye. ARTimes dit au site quand tu ouvres le salon multijoueur.
3. Les résultats de chaque spéciale partent au site dès qu'ils sont connus, avec les SteamID des
   pilotes pour que le site les reconnaisse. En haut de l'accueil, la carte du rallye montre
   chaque spéciale : envoyée ✓, terminée et en cours d'envoi ↑, en cours ▶, à venir ○.
4. La page en direct prend le nom du rallye et démarre seule ; le site l'affiche, ou ARTimes la
   publie.
5. Après la dernière spéciale, ARTimes dit au site que le rallye est terminé.

Lance ou capture **avant** de créer ou de rejoindre le salon multijoueur : le jeu n'envoie le
SteamID, la nationalité et la voiture d'un pilote qu'à son arrivée.

#### Participer

![Accueil, onglet J'y participe : un rallye d'un autre hôte choisi, avec sa classe, le mot de passe du salon et son programme, et le bouton Capturer en témoin](docs/screenshots/home-join.png)

- **Capturer en témoin** : la même capture que celle de l'hôte, sans rien écrire dans ta
  sauvegarde ; le site s'en sert pour vérifier les résultats de l'hôte. Clique avant de rejoindre
  le salon multijoueur.

#### Avant l'épreuve

- **M'entraîner** : écrit le rallye, avec sa voiture, dans le week-end de rallye hors ligne de ta
  sauvegarde (jeu fermé), pour le rouler seul avant l'épreuve. Hôte ou participant. Le site ne
  fixe pas d'adversaires : tu pars premier, face à 10 pilotes au niveau 100 % ; change-les dans
  le jeu.
- **Copier dans ma bibliothèque** : garde un rallye du site dans Rallyes, pour le modifier ou le
  garder pour plus tard.
- **Brouillons** : les rallyes pas encore publiés sur le site sont listés aussi, avec la mention
  **Brouillon**. Tu peux t'entraîner dessus ou les copier dans ta bibliothèque ; publie-les sur le
  site pour les lancer.

#### Quand la soirée ne se passe pas comme prévu

- **Un autre week-end dans le salon multijoueur** : ARTimes ne suit que les spéciales du rallye,
  dans l'ordre. Si le salon multijoueur en joue d'autres, l'accueil le dit et propose **Envoyer ce
  week-end…** : après confirmation, ce week-end part comme résultat du rallye. Le site compare un
  Ranked au programme et le met en attente de validation par un admin ; un rallye classique est
  publié tel quel.
- **Un rallye modifié sur le site après Lancer** : jusqu'à sa première spéciale, l'accueil propose
  **Réécrire le week-end** (le jeu doit être fermé) ; ARTimes suit ensuite le nouveau programme.
  Un témoin le suit tout seul, puisqu'il n'écrit rien.
- **Rallye classique sans programme** (publié avant le choix de ses spéciales ; jamais un Ranked) :
  Lancer n'écrit rien dans ta sauvegarde, tu règles le week-end dans le jeu. ARTimes démarre
  la capture et ouvre le Live ; une fois le rallye fini, tu envoies ses résultats depuis le Live,
  pour ce rallye, puis ARTimes l'arrête.
- **Arrêt, plantage, reprise** : Arrêter termine le rallye avant la fin. Après un plantage,
  ARTimes propose de le reprendre au démarrage suivant et renvoie les résultats qui n'ont pas pu
  partir. Si un envoi ne passe jamais une fois le rallye fini, **Abandonner l'envoi…** sur sa
  carte permet d'en lancer un autre.
- **Serveur planté** : si le salon multijoueur est quitté avant la fin (fermé, ou serveur perdu),
  **Relancer…** écrit dans ta sauvegarde un week-end des seules spéciales qui restent (ou tu le
  règles à la main si le jeu tourne). Couru dans un nouveau salon multijoueur, il part au site
  comme la suite du rallye, avec les spéciales déjà finies. Un salon fermé avant la fin de l'ES1
  ne demande rien : refais-le avec le même week-end, ARTimes le suit comme le rallye.
- **Envoyé** : un rallye envoyé jusqu'au bout reste dans la liste jusqu'à 12 heures après son
  départ prévu, avec la mention **Envoyé**. Le relancer demande confirmation : les nouveaux
  résultats d'un hôte remplacent ceux du site.

### Live : le classement en direct

![Écran Live : l'état de la capture, les spéciales, puis les panneaux du classement, de la page web, de Discord et des overlays](docs/screenshots/live.png)

Le Live lit le trafic réseau du jeu (droits administrateur, rien à installer pour la capture) et
marche sans compte.

En images : la capture libre, sans rallye du site
([1. capturer](docs/guide/fr/artimes-capture-libre-1-capture.png),
[2. partager le direct](docs/guide/fr/artimes-capture-libre-2-direct.png),
[3. envoyer les résultats](docs/guide/fr/artimes-capture-libre-3-envoi.png),
[4. les ajouter à un championnat](docs/guide/fr/artimes-capture-libre-4-championnat.png)),
et les [overlays en jeu et dans OBS](docs/guide/fr/artimes-overlays.png).

- Classement par spéciale et général, avec les temps intermédiaires, les pénalités, les abandons
  (pénalité d'abandon et règle *DNF – No Rejoin*) et la météo de chaque spéciale.
- Spéciales regroupées en rallyes, toutes seules pour un week-end de rallye du jeu.
- **Page web** sur ce PC et le réseau local, ou lien public `trycloudflare.com` (**Publier**),
  avec une option pour masquer les nationalités ou les temps intermédiaires.
- **Overlays** : classement et progression en fenêtres flottantes sur le jeu (premier plan, clic
  traversant, opacité du fond), ou en source navigateur dans OBS.
- **Discord** : le lien du direct, ou les résultats d'un rallye et le classement en images, par
  le webhook d'un salon Discord.
- **Envoyer à assettorallytimes**, après aperçu : les résultats d'un week-end libre (non lancé
  depuis l'accueil), que le site range « à ranger » jusqu'à ce que tu choisisses son
  championnat ; ou, pendant un rallye sans programme lancé depuis l'accueil, ceux de ce rallye,
  avec son identifiant.
- **Sessions** enregistrées au fil du jeu : **Charger une session…** reprend le classement après un
  plantage. Pendant un rallye du site, le tableau est celui du rallye : ni nouvelle session, ni
  session chargée, ni changement des groupes, qui enverraient moins de spéciales que le site n'en a.
- **Avancé** : serveurs de résultats (clés `acrlt1:`), fichiers de capture et journal d'activité.

### Rallyes : des week-ends de rallye écrits dans le jeu

![Écran Rallyes : à gauche les week-ends de rallye de la sauvegarde et la bibliothèque ; dans l'éditeur, le rallye choisi, son calendrier et ses règles](docs/screenshots/rallies.png)

Marche sans compte.

- Une **bibliothèque** de rallyes : toutes les options des menus Week-end de rallye du jeu et le
  calendrier spéciale par spéciale. Chaque rallye est un fichier à partager ; **Importer…** ajoute
  celui d'un ami ; le poser dans le dossier de la bibliothèque marche aussi.
- **Écrire** dans la sauvegarde : le week-end de rallye hors ligne ou en ligne, ou les modes
  Spéciale unique ; la voiture aussi. Jamais pendant que le jeu tourne, qu'un rallye est en cours
  dans ce week-end ou qu'un anti-triche est à côté du jeu.
- **Copies de secours** avant chaque écriture, dans `SaveBackups` à côté de la sauvegarde (les 10
  dernières sont gardées), et **Restaurer**.
- **Créer sur assettorallytimes** : ouvre la page de création du site déjà remplie avec le rallye ;
  la date, la voiture et les pilotes se choisissent là-bas.

### Réglages et aide

- **Réglages** : la clé de ton compte assettorallytimes, le thème (clair, sombre ou comme
  Windows), la langue (français ou anglais), la version et le dossier de données. En français, les
  noms du jeu (spéciales, météos, parcs d'assistance, lieux, calendriers, options) sont aussi en
  français, quand le catalogue communautaire les a.
- **Aide** : une page, avec une section par écran ; le **?** à côté du titre de chaque écran ouvre
  sa section. En bas, des liens vers les guides du site et le Discord d'Assetto Rally Times.
- **Rapport de bug** (Aide, *En cas de problème*) : un `.zip` avec le journal et un résumé, à envoyer
  sur le Discord d'Assetto Rally Times (ticket ou salon aide), ou en message privé à un admin. Si ça
  ne suffit pas, l'admin peut demander le rapport complet, avec les sessions du Live et les
  sauvegardes que tu coches. Celui-là s'envoie en privé seulement : une session contient les SteamID
  des autres pilotes et des adresses IP. ARTimes n'envoie rien lui-même.

## Installation

ARTimes est un seul exe, sans installateur.

### 1. Télécharger ARTimes

Télécharge `ARTimes-win-x64.exe` dans la [dernière release](../../releases/latest), et range-le
dans un dossier à toi, par exemple `Documents\ARTimes`. ARTimes garde ses fichiers à côté
(réglages, bibliothèque de rallyes, sessions du Live, copies des dernières sauvegardes écrites, et
`ARTimes.log`, le journal, qui garde aussi ses quatre fichiers précédents de 1 Mo). Les cinq
dernières sessions du Live restent, et toutes celles des trois derniers jours, jusqu'à dix ;
chacune prend des dizaines de Mo. Dans un dossier où il ne peut
pas écrire, comme `Program Files`, ils vont dans `%LocalAppData%\ARTimes` ; Réglages → À propos
montre lequel. Un seul ARTimes est ouvert à la fois : le relancer ramène la fenêtre ouverte au
premier plan.

Pour vérifier le téléchargement, compare son SHA-256 avec celui de la page de la release
(`Get-FileHash ARTimes-win-x64.exe` dans PowerShell), ou vérifie que GitHub l'a construit depuis
ce dépôt, avec la [GitHub CLI](https://cli.github.com) :

```bat
gh attestation verify ARTimes-win-x64.exe --repo assettorallytimes/ARTimes
```

### Mises à jour

Une fois par jour, ARTimes regarde sur GitHub si une nouvelle version est publiée ; elle s'affiche
dans un bandeau vert au-dessus des écrans, et en **Mettre à jour** dans la barre du bas. **Plus
tard** cache le bandeau jusqu'à la version suivante (pas quand le site n'accepte plus la tienne) ;
la barre du bas la garde. **Voir les nouveautés** ou **Mettre à jour** affiche les notes, puis
**Mettre à jour et redémarrer** : ARTimes télécharge le nouvel exe, le vérifie (la taille et le
SHA-256 que GitHub donne pour lui, puis un démarrage d'essai), le met à la place de l'ancien et se
rouvre dessus. Rien ne s'installe sans ton accord, ni pendant un rallye lancé, une capture ou quand
la page du Live tourne : termine d'abord, puis clique de nouveau. Dans un dossier qu'ARTimes ne peut
pas écrire, ou si tu préfères, remplace l'exe à la main. **Réglages → À propos → Rechercher les
mises à jour** coupe la vérification.

### 2. Premier lancement : le runtime .NET 10

ARTimes tourne sur le **runtime .NET 10 Desktop** de Microsoft, qu'il ne contient pas. Il
s'installe une fois pour tout le PC ; Microsoft Update peut ensuite le tenir à jour.

1. Lance `ARTimes-win-x64.exe`. L'exe n'a pas encore de signature de code : Windows SmartScreen
   peut dire *Windows a protégé votre ordinateur* : **Informations complémentaires**, puis
   **Exécuter quand même**.
2. Si le runtime manque, un message dit qu'il faut installer .NET pour lancer l'application.
   Télécharge et lance
   [l'installateur du runtime .NET 10 Desktop](https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe)
   (Windows x64, dernière version, chez Microsoft). ARTimes ne peut pas l'installer lui-même :
   cette étape se fait une fois par PC.
3. Relance ARTimes.

### 3. Ta clé (pour l'accueil)

Sur assettorallytimes.com, génère une clé dans **Mon compte → Compagnon → Générer une clé** (elle
commence par `acr_`) et copie-la tout de suite : le site ne l'affiche qu'une fois. Colle-la dans
**Réglages → Compte assettorallytimes**. Elle reste chiffrée pour ton compte Windows et ne
s'affiche plus jamais. Si le compagnon Assetto Rally Times a déjà une clé sur ce PC,
**L'utiliser** reprend celle-là.

### Ce qu'ARTimes utilise d'autre

- **Les droits administrateur, pour le Live seulement.** La capture lit le trafic réseau du jeu, ce
  que Windows réserve aux administrateurs. ARTimes s'ouvre sans ces droits ; l'écran Live (et
  Lancer ou Capturer en témoin dans l'accueil) le redémarre avec eux, après l'invite de Windows.
- **WebView2**, pour les overlays et les images Discord : fourni avec Windows 11 et un Windows 10 à
  jour. S'il manque, l'overlay le dit et donne le lien vers le
  [runtime WebView2](https://developer.microsoft.com/microsoft-edge/webview2/) de Microsoft
  (*Evergreen*). Son cache va dans `%LocalAppData%\ARTimes\WebView2`, jamais à côté de l'exe.
- **cloudflared**, le programme de tunnel de Cloudflare, pour **Publier** dans le Live (un lien
  public `trycloudflare.com` vers la page web). Rien à installer : à l'ouverture de l'écran Live,
  ARTimes le télécharge depuis les [releases officielles de Cloudflare](https://github.com/cloudflare/cloudflared/releases)
  dans `%LocalAppData%\ARTimes`, vérifie la signature de code de Cloudflare avant chaque lancement,
  et cherche une version plus récente au plus une fois par mois. Il ne tourne que pendant que la
  page est publiée.

## Ce qu'il envoie

Sans compte, rien ne part, sauf ce que tu publies toi-même depuis le Live (page web, Discord,
serveur de résultats). Avec la clé de ton compte, ARTimes envoie à assettorallytimes.com, et à
lui seul :

- **un rallye lancé ou capturé en témoin** : les résultats de chaque spéciale. Pour chaque pilote
  du salon multijoueur : pseudo, nationalité, voiture, temps, et identifiants SteamID et EOS, qui
  permettent au site de reconnaître les pilotes, même ceux qui n'ont pas de compte. Le site dit ce
  qu'il en garde dans sa politique de confidentialité ;
- **les résultats envoyés à la main depuis le Live** (week-end libre, ou rallye sans programme) :
  les mêmes, une fois l'aperçu confirmé ;
- **la page en direct** : pseudos, temps et nationalités (sauf si l'hôte les masque), sans aucun
  identifiant.

La clé est chiffrée pour ton compte Windows et n'apparaît jamais dans un journal.

Autres connexions : GitHub (`api.github.com` une fois par jour, et le téléchargement d'une mise à
jour que tu acceptes), le téléchargement de cloudflared (ci-dessus), le tunnel Cloudflare pendant
que la page est publiée, Discord ou un serveur de résultats seulement si tu les règles dans le
Live, et `flagcdn.com`, d'où la page web, les overlays et les images Discord chargent les drapeaux
des pilotes (le navigateur de chaque spectateur d'une page publiée aussi).

## Pour les développeurs

### Compiler

Prérequis : le [SDK .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0).

```bat
dotnet build src\ARTimes\ARTimes.csproj
```

`publish.bat` produit un seul `ARTimes.exe` dans `publish\`, qui demande le runtime .NET 10
Desktop.

Options de compilation :

- `-p:DiscordAvatarUrl=<URL>` : le logo devient l'avatar des messages Discord. L'adresse doit être
  publique et en HTTPS ; une release prend celle de `src/ARTimes/assets/ARTimes.png` à son
  étiquette. Sans elle, le logo apparaît dans le message.
- `-p:SiteUrl=<URL>` : un autre site qu'assettorallytimes.com (pour les tests).

### Tester

Les tests tournent sur tout système :

```bash
dotnet test tests/ARTimes.Tests
```

Sous Linux, l'application se compile avec `-p:EnableWindowsTargeting=true`, mais ne se lance pas.

Pour essayer l'accueil sans le vrai site, `tools/FakeSite` est un faux site local qui affiche une
clé de test :

```bat
dotnet run --project tools\FakeSite
dotnet build src\ARTimes\ARTimes.csproj -p:SiteUrl=http://localhost:5199
```

### Captures d'écran

Les captures du README (`docs/screenshots/`) se font sous Windows, sur des données inventées
seulement : `tools/FakeSite --demo` sert des rallyes inventés, un test à activer écrit un dossier de
démonstration (réglages, clé du site de démo, sauvegarde, bibliothèque), et `tools/shoot-window.ps1`
enregistre la fenêtre à une taille fixe. Une seule commande fait tout, du dossier de démonstration
aux quatre captures (elle demande les droits d'administrateur, dont Live a besoin) :

```bat
powershell -ExecutionPolicy Bypass -File tools\shoot-readme.ps1
```

`-Language fr -Output <dossier>` les prend en français, ailleurs, pour que celles du README restent
en anglais ; `-Guide` y ajoute les vues d'un guide du joueur (Réglages, M'entraîner, Capturer en
témoin), chacune avec un `.json` à côté qui dit où sont ses contrôles. Les cartes
« Bien débuter » (`docs/guide/`, en français et en anglais) en sont tirées ; celles de la capture
libre et des overlays sont redessinées d'après l'écran Live.

### Notes de version

`news.json` garde les notes de chaque version pour les joueurs, de la plus récente à la plus
ancienne, en anglais et en français (autant de phrases dans chaque langue ; un test le vérifie).
Ajoute l'entrée de la prochaine version avant de poser l'étiquette `vX.Y.Z` : le job de release
s'arrête si l'étiquette n'est pas sa première version. Le brouillon de release montre ces phrases
en points forts, les commits depuis l'étiquette précédente en dessous, et joint `news.json`, que
le site lit à `releases/latest/download/news.json`.

### Les bibliothèques de `lib/`

`lib/ACRLiveTiming.Core` et `lib/ACRSaveManager.Core` sont des copies des bibliothèques
d'[ACR Live Timing](https://github.com/FlorentDChamps/acr-live-timing) (l'écran Live) et
d'[ACR Save Manager](https://github.com/FlorentDChamps/acr-save-manager) (l'écran Rallyes), qui
continuent comme applications à part. Elles ne se modifient pas
ici : un correctif va dans leur dépôt, puis se recopie avec
`python tools/sync-libs.py --live-timing <dépôt> --save-manager <dépôt>` (`--check` compare).
`lib/sources.json` garde le commit de chaque copie.

## Licence

GNU General Public License, version 3 ou ultérieure : voir [LICENSE](LICENSE). Les bibliothèques
embarquées dans l'exe (WebView2, ProtectedData) gardent leurs propres licences : voir
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Les noms des spéciales, voitures, calendriers et options viennent du
[catalogue communautaire d'Assetto Corsa Rally](https://github.com/dminotte/assetto-corsa-rally-catalog),
sous CC BY 4.0.

Le logo d'Assetto Rally Times (`src/ARTimes/assets/ARTimes.ico` et `ARTimes.png`) appartient à
Assetto Rally Times, qui en permet l'usage à ARTimes. Il n'est pas couvert par la GPL : une version
modifiée distribuée sous un autre nom doit le remplacer.

ARTimes est un outil non officiel fait par des fans, ni affilié à Kunos Simulazioni, Supernova
Games Studios ou 505 Games, ni approuvé par eux. « Assetto Corsa » est une marque de ses
propriétaires respectifs, citée ici uniquement pour indiquer la compatibilité.
