using System.Xml;
using Verse;

namespace SaveOurShip2
{
	//Changes a part of a text and keeps the rest, so that later changes of the other mod still show up
	public class PatchOperationReplaceText : PatchOperationPathed
	{
		private string find = null;
		private string replace = "";

		protected override bool ApplyWorker(XmlDocument xml)
		{
			bool result = false;
			foreach (object item in xml.SelectNodes(xpath))
			{
				XmlNode node = (XmlNode)item;
				string text = node.InnerText;
				if (!text.Contains(find))
					continue;
				node.InnerText = text.Replace(find, replace).Replace("  ", " ").Trim();
				result = true;
			}
			return result;
		}
	}
}
