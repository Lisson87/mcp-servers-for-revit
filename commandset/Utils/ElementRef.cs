using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevitMCPCommandSet.Utils
{
    /// <summary>
    /// Client-side idempotency: a stable "ref" string is stored in the element
    /// comments (or mark, if comments are read-only) and used to skip elements
    /// that already exist when a batch is repeated after a timeout.
    /// </summary>
    public static class ElementRef
    {
        public static string Get(Element element)
        {
            if (element == null)
            {
                return null;
            }

            string comments = element
                .get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?
                .AsString();

            if (!string.IsNullOrWhiteSpace(comments))
            {
                return comments.Trim();
            }

            string mark = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString();
            return string.IsNullOrWhiteSpace(mark) ? null : mark.Trim();
        }

        public static bool Set(Element element, string value)
        {
            if (element == null || string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            Parameter comments = element.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            if (comments != null && !comments.IsReadOnly)
            {
                comments.Set(value);
                return true;
            }

            Parameter mark = element.get_Parameter(BuiltInParameter.ALL_MODEL_MARK);
            if (mark != null && !mark.IsReadOnly)
            {
                mark.Set(value);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Builds a ref-to-element map for one category. Elements without a ref
        /// are ignored.
        /// </summary>
        public static Dictionary<string, long> Load(IEnumerable<Element> elements)
        {
            var map = new Dictionary<string, long>(StringComparer.Ordinal);

            foreach (Element element in elements)
            {
                string value = Get(element);
                if (!string.IsNullOrWhiteSpace(value) && !map.ContainsKey(value))
                {
                    map[value] = element.Id.GetValue();
                }
            }

            return map;
        }
    }
}
