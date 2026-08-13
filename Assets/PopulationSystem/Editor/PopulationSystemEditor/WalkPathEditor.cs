using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

[CustomEditor(typeof(WalkPath))]
public class WalkPathEditor : Editor {

	public override void OnInspectorGUI()
	{
        //Debug.Log(1);
		WalkPath _WalkPath = target as WalkPath;


		DrawDefaultInspector();

        
        if(GUILayout.Button("Populate!"))
        {
        	if(_WalkPath.par != null)
            	DestroyImmediate(_WalkPath.par);

        	if(_WalkPath.peoplePrefabs != null && _WalkPath.peoplePrefabs.Length > 0 && _WalkPath.peoplePrefabs[0] != null)
            	_WalkPath.SpawnPeople();
        }

        if(GUILayout.Button("Remove people"))
        {
        	if(_WalkPath.par != null)
            	DestroyImmediate(_WalkPath.par);
        }

		if (GUILayout.Button("Fill Path Point"))
		{
			// 检查，如果_WalkPath.pathPoint已经有值就不取消操作，并警告输出日志。
			if (_WalkPath.pathPoint.Count > 0)
			{
				Debug.LogWarning("路径pathPoint有数据存在，请先清空，再重新填充。");
				return;
			}
			// 检查_WalkPath.pathPointTransform
			if (_WalkPath.pathPointTransform.Count > 0)
			{
				Debug.LogWarning("没有找到PathPointTransform子对象，请检查");
				return;
			}
			// 查找子对象上的point对象，将其下所有子对象的位置信息存储到一个列表中
			var pointsRoot = _WalkPath.transform.Find("points");
			if (pointsRoot == null)
			{
				Debug.LogWarning("没有找到PathPoint子对象，请检查");
				return;
			}
			for (int i = 0; i < pointsRoot.childCount; i++)
			{
				var point = pointsRoot.GetChild(i);
				_WalkPath.pathPoint.Add(point.position);
				_WalkPath.pathPointTransform.Add(point.gameObject);
				// 输出日志，包含子对象名称，及位置信息
				Debug.Log($"添加点：{_WalkPath.pathPointTransform[i].name}，索引：{i}，位置： {_WalkPath.pathPoint[i]}");
			}
        }

        EditorGUILayout.Space();

    
		if(_WalkPath.peoplePrefabs == null || _WalkPath.peoplePrefabs.Length == 0 || _WalkPath.peoplePrefabs[0] == null)
			Debug.LogWarning("To create a path must be at least 1 people prefab");
        
	}
}
