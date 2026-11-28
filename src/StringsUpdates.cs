using System;

namespace AIMeter
{
    internal static partial class L
    {
        /// <summary>Update check strings in Settings → About and its notification, registered like the welcome strings.</summary>
        private static void RegisterUpdateStrings()
        {
            string[] languages = { "it", "es", "fr", "de", "pt" };
            string[][] rows =
            {
                new[] { "Updates", "Aggiornamenti", "Actualizaciones", "Mises à jour", "Updates", "Atualizações" },
                new[] { "Check for updates", "Controlla gli aggiornamenti", "Buscar actualizaciones", "Rechercher des mises à jour", "Nach Updates suchen", "Procurar atualizações" },
                new[] { "Looks for new versions on GitHub once a day",
                        "Cerca nuove versioni su GitHub una volta al giorno",
                        "Busca nuevas versiones en GitHub una vez al día",
                        "Recherche les nouvelles versions sur GitHub une fois par jour",
                        "Sucht einmal täglich auf GitHub nach neuen Versionen",
                        "Procura novas versões no GitHub uma vez por dia" },
                new[] { "Include pre-releases", "Includi le versioni di anteprima", "Incluir versiones preliminares", "Inclure les préversions", "Vorabversionen einbeziehen", "Incluir versões de pré-lançamento" },
                new[] { "Beta and release candidate versions, which can be less stable",
                        "Versioni beta e release candidate, che possono essere meno stabili",
                        "Versiones beta y candidatas, que pueden ser menos estables",
                        "Versions bêta et candidates, qui peuvent être moins stables",
                        "Beta- und Release-Candidate-Versionen, die weniger stabil sein können",
                        "Versões beta e candidatas, que podem ser menos estáveis" },
                new[] { "AI Meter {0} is available", "AI Meter {0} è disponibile", "AI Meter {0} está disponible", "AI Meter {0} est disponible", "AI Meter {0} ist verfügbar", "O AI Meter {0} está disponível" },
                new[] { "Installed version: {0}", "Versione installata: {0}", "Versión instalada: {0}", "Version installée : {0}", "Installierte Version: {0}", "Versão instalada: {0}" },
                new[] { "Release page", "Pagina della versione", "Página de la versión", "Page de la version", "Versionsseite", "Página da versão" },
                new[] { "Updates are installed by the Microsoft Store", "Gli aggiornamenti sono installati dal Microsoft Store", "Microsoft Store instala las actualizaciones", "Les mises à jour sont installées par le Microsoft Store", "Updates werden vom Microsoft Store installiert", "As atualizações são instaladas pela Microsoft Store" },
                new[] { "Checking for updates…", "Ricerca degli aggiornamenti…", "Buscando actualizaciones…", "Recherche de mises à jour…", "Suche nach Updates…", "Procurando atualizações…" },
                new[] { "AI Meter is up to date", "AI Meter è aggiornato", "AI Meter está actualizado", "AI Meter est à jour", "AI Meter ist auf dem neuesten Stand", "O AI Meter está atualizado" },
                new[] { "Couldn't reach the Microsoft Store", "Non è stato possibile contattare il Microsoft Store", "No se pudo contactar con Microsoft Store", "Impossible de joindre le Microsoft Store", "Der Microsoft Store ist nicht erreichbar", "Não foi possível contatar a Microsoft Store" },
                new[] { "An update is available", "È disponibile un aggiornamento", "Hay una actualización disponible", "Une mise à jour est disponible", "Ein Update ist verfügbar", "Há uma atualização disponível" },
                new[] { "Update", "Aggiorna", "Actualizar", "Mettre à jour", "Aktualisieren", "Atualizar" },
                new[] { "Updating…", "Aggiornamento in corso…", "Actualizando…", "Mise à jour en cours…", "Wird aktualisiert…", "Atualizando…" },
                new[] { "Couldn't update. Try again from the Microsoft Store.", "Non è stato possibile aggiornare. Riprova dal Microsoft Store.", "No se pudo actualizar. Inténtalo de nuevo desde Microsoft Store.", "Impossible de mettre à jour. Réessayez depuis le Microsoft Store.", "Die Aktualisierung ist fehlgeschlagen. Versuche es erneut über den Microsoft Store.", "Não foi possível atualizar. Tente novamente pela Microsoft Store." },
                new[] { "Open the Store", "Apri lo Store", "Abrir la Store", "Ouvrir le Store", "Store öffnen", "Abrir a Store" },
            };
            foreach (string[] row in rows)
                for (int i = 0; i < languages.Length; i++) Register(languages[i], row[0], row[i + 1]);
        }
    }
}
