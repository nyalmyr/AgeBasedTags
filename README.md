# AgeBasedTags

Plugin Jellyfin : attribue aux films et séries un tag `AGE+<âge>` à partir des certifications TMDB, pour les listes de tags autorisés des comptes enfants.

## Version 1.1.2

Cible : Jellyfin **12.4.0** / .NET **10**. Les sources ont été reconstituées depuis le plugin 1.0.0 installé, puis corrigées et testées ; elles ne constituent pas la récupération de son historique Git original.

- Une seule requête TMDB par film/série, au lieu d'une par pays.
- Ordre des pays configurable, conservé lors de la mise à jour. Dans le premier pays exploitable, retenir l'âge le plus élevé parmi ses certifications connues.
- Erreurs HTTP (dont 401/429/500), réponse malformée ou mapping invalide : arrêt de l'opération, sans remplacer le tag du titre par « introuvable ». Un scan déjà partiellement exécuté n'est pas une transaction globale.
- Ne gère que les tags valides du préfixe configuré ; préserve notamment `AGENT` et `AGE OF EMPIRES`.
- Âge absent ou non mappé : `AGE+NotFound`, jamais `AGE+0` par défaut.
- Baisse d'âge bloquée par défaut : l'ancien âge plus élevé est conservé. L'option explicite **Autoriser les baisses d'âge** peut élargir l'accès des enfants ; vérifier une simulation d'abord.
- Mode **Simulation** : calcul et journalisation sans écriture dans la bibliothèque.
- Traitement automatique des ajouts/mises à jour de la bibliothèque, sans reclassement systématique des titres déjà classés.

## Installation

Construire avec le SDK .NET 10 :

```sh
dotnet test tests -c Release
dotnet build src -c Release
```

Copier uniquement `src/bin/Release/net10.0/Jellyfin.Plugin.AgeBasedTags.dll` et `meta.json` dans le dossier `plugins/AgeBasedTags` de Jellyfin, puis redémarrer Jellyfin. Conserver une copie privée de l'ancien plugin et de sa configuration pour revenir en arrière. Ne pas copier les DLL de Jellyfin ou des frameworks fournies par NuGet.

Dans la configuration du plugin : saisir sa propre clé TMDB, vérifier le mapping et l'ordre des pays, activer **Simulation**, puis lancer la tâche **AgeBasedTags - Scan (TMDB)**. Examiner le journal `scanlogs` avant de désactiver la simulation et relancer. Les journaux contiennent des titres/identifiants de bibliothèque : ne pas les publier. Ne jamais publier le fichier XML de configuration qui contient la clé TMDB.

## Restrictions des comptes enfants

Configurer Jellyfin pour **autoriser uniquement** les tags voulus (par exemple `AGE+0`, `AGE+6`, `AGE+7`, `AGE+10`). Ne jamais autoriser `AGE+NotFound`. Les nouveaux contenus sans tag restent exclus de cette liste. Vérifier chaque compte enfant et l'accès aux épisodes après tout changement de politique.

Le plugin ne modifie pas les utilisateurs ni leurs politiques. Les tags des séries sont synchronisés sur leurs saisons et épisodes, y compris lors de l'ajout d'un épisode à une série déjà classée. Les anciens tags d'âge plus permissifs des descendants sont remplacés. Un âge enfant déjà plus élevé reste conservé sauf autorisation des baisses d'âge. Une série non classée transmet `AGE+NotFound` à ses descendants. L'âge numérique le plus élevé déjà présent sur une saison ou un épisode remonte aussi à la série : Jellyfin peut autoriser les descendants via un tag parent permissif. Cette propagation conservatrice reste active tant que les baisses d'âge ne sont pas autorisées. Les autres tags sont conservés. Il faut conserver le même préfixe que les listes autorisées des comptes.

Les certifications nationales et leur conversion configurable ne sont pas une garantie qu'un film convient à chaque enfant. Une série peut contenir des épisodes plus sensibles que sa classification globale. La version actuelle ne réévalue pas automatiquement les certifications déjà enregistrées : lancer un scan pour les actualiser. Les erreurs réseau d'un événement automatique seront réessayées au prochain événement ou scan, pas par une file persistante. Les journaux doivent être purgés périodiquement par l'exploitant.

Sources API : [TMDB release dates](https://developer.themoviedb.org/reference/movie-release-dates), [TMDB TV content ratings](https://developer.themoviedb.org/reference/tv-series-content-ratings), [installation des plugins Jellyfin](https://jellyfin.org/docs/general/server/plugins/).

Ce produit utilise l'API TMDB mais n'est ni approuvé ni certifié par TMDB.
