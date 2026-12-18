using System;

namespace AIMeter
{
    internal static partial class L
    {
        /// <summary>Provider-ordering strings are registered after all shared translation dictionaries initialise.</summary>
        private static void RegisterOrderStrings()
        {
            string[] languages = { "it", "es", "fr", "de", "pt" };
            string[][] rows =
            {
                new[] { "Sort by:", "Ordina per:", "Ordenar por:", "Trier par :", "Sortieren nach:", "Classificar por:" },
                new[] { "The order of the cards in the panel, the desktop widget and the taskbar pill.", "L'ordine delle schede nel pannello, nel widget desktop e nella pillola della barra delle applicazioni.", "El orden de las tarjetas en el panel, el widget de escritorio y la píldora de la barra de tareas.", "L'ordre des cartes dans le panneau, le widget de bureau et la pastille de la barre des tâches.", "Die Reihenfolge der Karten im Panel, im Desktop-Widget und in der Taskleisten-Pille.", "A ordem dos cartões no painel, no widget da área de trabalho e na pílula da barra de tarefas." },
                new[] { "Search services", "Cerca servizi", "Buscar servicios", "Rechercher des services", "Dienste suchen", "Pesquisar serviços" },
                new[] { "{0} service found", "{0} servizio trovato", "{0} servicio encontrado", "{0} service trouvé", "{0} Dienst gefunden", "{0} serviço encontrado" },
                new[] { "{0} services found", "{0} servizi trovati", "{0} servicios encontrados", "{0} services trouvés", "{0} Dienste gefunden", "{0} serviços encontrados" },
                new[] { "Name (A to Z)", "Nome (A a Z)", "Nombre (A a Z)", "Nom (A à Z)", "Name (A bis Z)", "Nome (A a Z)" },
                new[] { "Name (Z to A)", "Nome (Z a A)", "Nombre (Z a A)", "Nom (Z à A)", "Name (Z bis A)", "Nome (Z a A)" },
                new[] { "Usage (Most used)", "Utilizzo (più usato)", "Uso (más usado)", "Utilisation (plus utilisée)", "Nutzung (am häufigsten genutzt)", "Utilização (mais usada)" },
                new[] { "Usage (Least used)", "Utilizzo (meno usato)", "Uso (menos usado)", "Utilisation (moins utilisée)", "Nutzung (am wenigsten genutzt)", "Utilização (menos usada)" },
                new[] { "Manual", "Manuale", "Manual", "Manuel", "Manuell", "Manual" },
                new[] { "Drag the services to set their order.", "Trascina i servizi per impostarne l'ordine.", "Arrastra los servicios para establecer su orden.", "Faites glisser les services pour définir leur ordre.", "Ziehe die Dienste, um ihre Reihenfolge festzulegen.", "Arraste os serviços para definir a ordem." },
            };
            foreach (string[] row in rows)
                for (int i = 0; i < languages.Length; i++) Register(languages[i], row[0], row[i + 1]);
        }
    }
}