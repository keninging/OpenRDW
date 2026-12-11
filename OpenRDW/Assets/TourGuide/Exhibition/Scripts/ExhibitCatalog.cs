using System;
using System.Linq;
using UnityEngine;

namespace DigitalMuseum.Exhibition
{
    [Serializable]
    public sealed class ExhibitionCatalog
    {
        public string exhibitionTitle;
        public string exhibitionSubtitle;
        public string intro;
        public ExhibitData[] exhibits;

        public ExhibitData Find(string id)
        {
            if (exhibits == null || string.IsNullOrEmpty(id))
                return null;

            return exhibits.FirstOrDefault(item => item != null && item.id == id);
        }
    }

    [Serializable]
    public sealed class ExhibitData
    {
        public string id;
        public string title;
        public string subtitle;
        public string dynasty;
        public string category;
        public string gallery;
        public string provenance;
        public string summary;
        public string[] description;
        public string[] highlights;
        public string[] keywords;
        public ExhibitRelation relation;
        public string standId;
        public float targetHeight = 0.78f;
        public float rotationY;
        public string sourceNote;
    }

    [Serializable]
    public sealed class ExhibitRelation
    {
        public string theme;
        public string label;
        public string description;
        public string[] relatedIds;
    }
}

